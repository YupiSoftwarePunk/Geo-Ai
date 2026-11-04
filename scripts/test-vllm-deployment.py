"""Static deployment checks: Docker Compose config only; no pull, engine or GPU."""

import contextlib
import io
import json
import os
import runpy
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
LAUNCHER = runpy.run_path(str(ROOT / "scripts/start-vllm.py"))


class RuntimeChecks(unittest.TestCase):
    def setUp(self):
        self.env = {"VLLM_GPU_0": "GPU-11111111-1111-1111-1111-111111111111",
                    "VLLM_GPU_1": "GPU-22222222-2222-2222-2222-222222222222"}

    def test_loopback_offline_launch_and_no_request_logging(self):
        args = LAUNCHER["command"](self.env)
        self.assertEqual("127.0.0.1", args[args.index("--host") + 1])
        self.assertEqual("2", args[args.index("--tensor-parallel-size") + 1])
        self.assertIn("--no-enable-log-requests", args)
        self.assertIn("--no-enable-log-outputs", args)
        self.assertNotIn("--api-key", args)
        self.assertNotIn("--trust-remote-code", args)

    def test_invalid_configuration_is_rejected(self):
        for values in ({"VLLM_GPU_1": self.env["VLLM_GPU_0"]}, {"VLLM_GPU_0": "0"},
                       {"VLLM_MAX_MODEL_LEN": "0"}, {"VLLM_MAX_NUM_SEQS": "-1"},
                       {"VLLM_GPU_MEMORY_UTILIZATION": "nan"},
                       {"VLLM_GPU_MEMORY_UTILIZATION": "1"}, {"VLLM_SERVED_MODEL": "bad alias"}):
            with self.subTest(values=values), self.assertRaises(ValueError):
                LAUNCHER["command"]({**self.env, **values})

    def test_secret_validation(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "key"
            for content in ("", "short", "a" * 32 + "\nb", "a" * 4097):
                path.write_text(content, encoding="utf-8")
                with self.assertRaises(ValueError):
                    LAUNCHER["credential"](path)
            path.write_text("a" * 48 + "\n", encoding="utf-8")
            self.assertEqual("a" * 48, LAUNCHER["credential"](path))

    def test_failure_does_not_print_secret_or_exception(self):
        error = io.StringIO()
        with patch.object(LAUNCHER["credential"].__globals__["Path"], "stat",
                          side_effect=OSError("private-marker")), contextlib.redirect_stderr(error):
            self.assertEqual(1, LAUNCHER["main"]())
        self.assertNotIn("private-marker", error.getvalue())

    def test_readiness_requires_expected_alias(self):
        class Response:
            status = 200

            def __enter__(self):
                return self

            def __exit__(self, *args):
                pass

            def read(self, size):
                return b'{"data":[{"id":"other-model"}]}'

        with patch("urllib.request.OpenerDirector.open", return_value=Response()), self.assertRaises(ValueError):
            LAUNCHER["health"]("a" * 48, "geo-ai-qwen")

    def test_snapshot_failure_prevents_runtime_execution(self):
        globals_ = LAUNCHER["main"].__globals__
        error = io.StringIO()
        with patch.dict(os.environ, self.env), patch.object(sys, "argv", ["start-vllm.py"]), \
                patch.dict(globals_, {"credential": lambda path: "test-marker" * 4}), \
                patch("runpy.run_path", return_value={"verify": lambda *args: (_ for _ in ()).throw(ValueError())}), \
                patch("os.execvp") as execute, contextlib.redirect_stderr(error):
            self.assertEqual(1, LAUNCHER["main"]())
            execute.assert_not_called()
        self.assertNotIn("test-marker", error.getvalue())

    def test_verified_snapshot_executes_without_credential_in_argv(self):
        globals_ = LAUNCHER["main"].__globals__
        key = "test-marker" * 4
        with patch.dict(os.environ, self.env), patch.object(sys, "argv", ["start-vllm.py"]), \
                patch.dict(globals_, {"credential": lambda path: key}), \
                patch("runpy.run_path", return_value={"verify": lambda *args: None}), \
                patch("os.execvp") as execute:
            LAUNCHER["main"]()
            execute.assert_called_once()
            self.assertNotIn(key, str(execute.call_args))
            self.assertEqual(key, os.environ["VLLM_API_KEY"])


class ComposeChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory(prefix="geo-ai-compose-")
        cls.addClassCleanup(cls.temp.cleanup)
        directory = Path(cls.temp.name)
        cls.env_file = directory / "server.env"
        cls.env_file.write_text("\n".join([
            "MODEL_SNAPSHOT_DIRECTORY=" + directory.as_posix(),
            "SECRETS_DIR=" + directory.as_posix(), "TLS_DIRECTORY=" + directory.as_posix(),
            "VLLM_GPU_0=GPU-11111111-1111-1111-1111-111111111111",
            "VLLM_GPU_1=GPU-22222222-2222-2222-2222-222222222222",
        ]), encoding="utf-8")
        cls.env = {key: value for key, value in os.environ.items() if not (
            key.startswith(("VLLM_", "INFERENCE_", "OLLAMA_", "FRONTEND_")) or
            key in ("MODEL_SNAPSHOT_DIRECTORY", "SECRETS_DIR", "TLS_DIRECTORY"))}
        result = cls.resolve()
        if result.returncode:
            raise RuntimeError("docker compose config failed: " + result.stderr)
        cls.config = json.loads(result.stdout)

    @classmethod
    def resolve(cls, env_file=None):
        return subprocess.run(["docker", "compose", "--env-file", str(env_file or cls.env_file),
                               "-f", "compose.yaml", "-f", "deploy/compose.vllm.yaml",
                               "config", "--format", "json"], cwd=ROOT, env=cls.env,
                              capture_output=True, text=True, timeout=30)

    def test_pins_and_read_only_mounts(self):
        runtime = self.config["services"]["vllm"]
        lock = json.loads((ROOT / "deploy/model.lock.json").read_text(encoding="utf-8"))
        self.assertEqual(lock["runtime"]["repository"] + "@" + lock["runtime"]["digest"], runtime["image"])
        for mount in runtime["volumes"]:
            if mount["type"] == "bind":
                self.assertTrue(mount["read_only"])
                self.assertFalse(mount["bind"]["create_host_path"])
                if mount["target"] != "/models/qwen":
                    self.assertTrue(Path(mount["source"]).is_file(), mount["source"])

    def test_network_and_gpu_isolation(self):
        services = self.config["services"]
        self.assertFalse(services["app"].get("gpus"))
        self.assertEqual("service:app", services["vllm"]["network_mode"])
        self.assertEqual({"frontend", "database", "vector"}, set(services["app"]["networks"]))
        self.assertEqual({"vector"}, set(services["qdrant"]["networks"]))
        self.assertTrue(self.config["networks"]["vector"]["internal"])
        for name in ("vllm", "qdrant", "app"):
            self.assertFalse(services[name].get("ports"))
        devices = services["vllm"]["deploy"]["resources"]["reservations"]["devices"]
        self.assertEqual(2, len(devices[0]["device_ids"]))
        self.assertEqual("service_started", services["vllm"]["depends_on"]["app"]["condition"])
        self.assertNotIn("vllm", services["app"]["depends_on"])

    def test_no_bundled_services_or_plaintext_credentials(self):
        services = self.config["services"]
        app = services["app"]["environment"]
        self.assertEqual("false", app["START_LOCAL_SERVICES"])
        self.assertEqual("1", app["OLLAMA_WORKERS"])
        self.assertEqual("openai", app["INFERENCE_PROVIDER"])
        runtime = services["vllm"]["environment"]
        self.assertEqual(app["INFERENCE_CONTEXT_LENGTH"], runtime["VLLM_MAX_MODEL_LEN"])
        self.assertEqual(app["INFERENCE_MODEL"], runtime["VLLM_SERVED_MODEL"])
        self.assertEqual("1", runtime["HF_HUB_OFFLINE"])
        for name in ("app", "vllm"):
            self.assertNotIn("VLLM_API_KEY", services[name]["environment"])
            self.assertNotIn("INFERENCE_API_KEY", services[name]["environment"])
            self.assertIn("inference_api_key", [item["source"] for item in services[name]["secrets"]])
        targets = {v["target"] for v in services["app"]["volumes"]}
        self.assertEqual({"/app/documents", "/app/keys"}, targets)

    def test_missing_required_server_settings_fail(self):
        path = Path(self.temp.name) / "missing.env"
        path.write_text("VLLM_GPU_0=\nVLLM_GPU_1=\nMODEL_SNAPSHOT_DIRECTORY=\n", encoding="utf-8")
        self.assertNotEqual(0, self.resolve(path).returncode)


if __name__ == "__main__":
    unittest.main()
