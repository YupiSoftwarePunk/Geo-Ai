"""Synthetic protocol and operational-check tests. No Docker Engine, model or GPU."""

import contextlib
import copy
import io
import json
import os
import runpy
import sys
import tempfile
import threading
import unittest
import urllib.error
from pathlib import Path
from unittest.mock import Mock, patch

ROOT = Path(__file__).resolve().parents[1]
PROBE = runpy.run_path(str(ROOT / "scripts/probe-vllm.py"))
OPS = runpy.run_path(str(ROOT / "scripts/check-vllm-server.py"))


def stream(text="База данных хранит информацию.", finish="stop", done=True):
    events = [{"choices": [{"delta": {"role": "assistant"}}]},
              {"choices": [{"delta": {"content": text}}]},
              {"choices": [{"delta": {}, "finish_reason": finish}]}]
    data = b"".join(b"data: " + json.dumps(event).encode() + b"\n\n" for event in events)
    return io.BytesIO(data + (b"data: [DONE]\n\n" if done else b""))


class ProbeChecks(unittest.TestCase):
    def test_russian_stream_measures_first_content_and_completion(self):
        times = iter([11, 14])
        result = PROBE["read_stream"](stream(), 10, lambda: next(times))
        self.assertEqual(1, result["ttftSeconds"])
        self.assertEqual(4, result["totalSeconds"])
        self.assertTrue(result["russianTextPresent"])
        self.assertNotIn("База", json.dumps(result, ensure_ascii=False))

    def test_incomplete_non_russian_and_invalid_streams_fail(self):
        for response in (stream(done=False), stream(finish=None), stream(text="English only"),
                         stream(text=""), io.BytesIO(b'data: {"error":{"message":"private-marker"}}\n'),
                         io.BytesIO(b"data: invalid-json\n"), io.BytesIO(b"data: " + b"a" * 65536)):
            with self.subTest(), self.assertRaises(Exception):
                PROBE["read_stream"](response, 0)

    def test_request_is_loopback_and_key_only_in_header(self):
        opener = Mock()
        PROBE["request"](opener, "alias", "private-marker", True, 45)
        request = opener.open.call_args.args[0]
        self.assertEqual("http://127.0.0.1:8000/v1/chat/completions", request.full_url)
        self.assertNotIn(b"private-marker", request.data)
        self.assertEqual("Bearer private-marker", request.get_header("Authorization"))
        self.assertEqual(45, opener.open.call_args.kwargs["timeout"])

    def test_negative_request_requires_expected_status(self):
        for code in (401, 403):
            opener = Mock()
            opener.open.side_effect = urllib.error.HTTPError("unused", code, "private-marker", {}, io.BytesIO())
            self.assertEqual(code, PROBE["rejection"](opener, "alias", None, {401, 403}))
        opener.open.side_effect = urllib.error.HTTPError("unused", 503, "private-marker", {}, io.BytesIO())
        with self.assertRaises(PROBE["ProbeError"]):
            PROBE["rejection"](opener, "alias", None, {401, 403})

    def test_redirects_are_prohibited(self):
        self.assertIsNone(PROBE["NoRedirect"]().redirect_request(None, None, 302, "", {}, "https://external"))

    def test_timeout_is_terminal_and_diagnostics_are_sanitized(self):
        globals_ = PROBE["main"].__globals__
        out = io.StringIO()
        secret_path = Mock(return_value=Mock(read_text=Mock(return_value="private-marker")))
        with patch.dict(globals_, {"Path": secret_path, "signal": Mock(),
                                  "probe": Mock(side_effect=TimeoutError("private-marker response"))}), \
                patch.dict(os.environ, {"VLLM_SERVED_MODEL": "alias"}), contextlib.redirect_stdout(out):
            self.assertEqual(1, PROBE["main"]())
        self.assertEqual({"status": "FAIL", "code": "inference_probe_failed"}, json.loads(out.getvalue()))


class ServerChecks(unittest.TestCase):
    def setUp(self):
        lock = json.loads((ROOT / "deploy/model.lock.json").read_text(encoding="utf-8"))
        self.resolved = {"name": "doc-reader", "networks": {"frontend": {"internal": True, "name": "private-network"}},
            "services": {"app": {"networks": {"frontend": {}}, "environment": {
                "INFERENCE_MODEL": "alias", "INFERENCE_CONTEXT_LENGTH": "4096",
                "INFERENCE_DEADLINE_SECONDS": "600", "START_LOCAL_SERVICES": "false"}},
                "vllm": {"image": lock["runtime"]["repository"] + "@" + lock["runtime"]["digest"],
                    "network_mode": "service:app", "entrypoint": ["python3", "start-vllm.py"],
                    "shm_size": 2147483648, "environment": {
                        "VLLM_SERVED_MODEL": "alias", "VLLM_MAX_MODEL_LEN": "4096", "VLLM_MAX_NUM_SEQS": "1",
                        "VLLM_GPU_MEMORY_UTILIZATION": "0.85",
                        "VLLM_GPU_0": "GPU-11111111-1111-1111-1111-111111111111",
                        "VLLM_GPU_1": "GPU-22222222-2222-2222-2222-222222222222"},
                    "volumes": [{"type": "bind", "target": "/models/qwen", "source": "/srv/model", "read_only": True,
                                 "bind": {"create_host_path": False}}]}}}
        self.before = {"status": "PASS", "mode": "accept", "phase": "baseline", "settingsSha256": "same",
                       "runtimeImageId": "pinned-id", "containers": {"app": "old-app", "vllm": "old-vllm"},
                       "startedAt": {"app": "before", "vllm": "before"}}
        self.after = {**self.before, "startedAt": {"app": "after", "vllm": "after"}}

    def test_report_whitelist_excludes_credentials(self):
        self.resolved["services"]["app"]["environment"]["INFERENCE_API_KEY"] = "private-marker"
        selected = OPS["selected_settings"](self.resolved)
        self.assertNotIn("private-marker", json.dumps(selected))
        self.assertEqual("alias", selected["alias"])

    def test_unsafe_merge_is_rejected(self):
        for mutation in (lambda c: c["services"]["app"].update(ports=["8000:8000"]),
                         lambda c: c["services"]["app"]["environment"].update(INFERENCE_CONTEXT_LENGTH="8192"),
                         lambda c: c["services"]["vllm"].update(network_mode="host"),
                         lambda c: c["networks"]["frontend"].update(internal=False)):
            candidate = copy.deepcopy(self.resolved)
            mutation(candidate)
            with self.assertRaises(OPS["CheckError"]):
                OPS["selected_settings"](candidate)

    def test_restart_and_recreate_require_correct_identities(self):
        OPS["compare_baseline"](self.before, self.after, self.before["containers"], "pinned-id", "after-restart")
        new = {"app": "new-app", "vllm": "new-vllm"}
        OPS["compare_baseline"](self.before, self.after, new, "pinned-id", "after-recreate")
        for phase, ids in (("after-restart", new), ("after-recreate", self.before["containers"]),
                           ("after-recreate", {"app": "new-app", "vllm": "old-vllm"})):
            with self.assertRaises(OPS["CheckError"]):
                OPS["compare_baseline"](self.before, self.before, ids, "pinned-id", phase)

    def test_running_twice_without_restart_is_not_recovery_evidence(self):
        with self.assertRaises(OPS["CheckError"]):
            OPS["compare_baseline"](self.before, self.before, self.before["containers"], "pinned-id", "after-restart")

    def test_changed_or_failed_baseline_is_rejected(self):
        for values in ({"status": "FAIL"}, {"settingsSha256": "changed"}, {"runtimeImageId": "changed"}):
            with self.assertRaises(OPS["CheckError"]):
                OPS["compare_baseline"]({**self.before, **values}, self.before, self.before["containers"],
                                        "pinned-id", "after-restart")

    def test_stale_sidecar_namespace_is_rejected(self):
        app = {"Id": "new-app", "State": {"Running": True}, "HostConfig": {}}
        runtime = {"Id": "runtime", "State": {"Running": True},
                   "HostConfig": {"NetworkMode": "container:old-app"}}
        outputs = ["app-id", json.dumps([app]), "runtime-id", json.dumps([runtime])]
        with patch.dict(OPS["containers"].__globals__, {"run": Mock(side_effect=outputs)}), \
                self.assertRaises(OPS["CheckError"]):
            OPS["containers"](self.resolved)

    def test_remote_docker_endpoint_is_rejected(self):
        with patch.dict(os.environ, {"DOCKER_HOST": "tcp://remote:2375", "DOCKER_CONTEXT": ""}), \
                self.assertRaises(OPS["CheckError"]):
            OPS["require_local_engine"]()
        with patch.dict(os.environ, {"DOCKER_HOST": "unix:///run/user/1000/docker.sock", "DOCKER_CONTEXT": ""}):
            OPS["require_local_engine"]()

    def test_acceptance_collects_ready_inference_and_sampled_memory(self):
        settings = OPS["selected_settings"](self.resolved)
        def detail(name):
            service = self.resolved["services"][name]
            return {"Id": name + "-id", "Image": "pinned-id", "State": {"StartedAt": "now"},
                    "Config": {"Env": [k + "=" + v for k, v in service["environment"].items()]}}
        app, runtime = detail("app"), detail("vllm")
        app["NetworkSettings"] = {"Networks": {"private-network": {}}}
        runtime["Config"].update(Image=settings["image"], Entrypoint=["python3", "start-vllm.py"])
        runtime["HostConfig"] = {"DeviceRequests": [{"DeviceIDs": settings["gpuUuids"]}]}
        runtime["Mounts"] = [{"Destination": "/models/qwen", "Source": "/srv/model", "Type": "bind", "RW": False}]
        sampled = threading.Event()
        def memory():
            sampled.set()
            return [{"uuid": uuid, "memory.used": "1234"} for uuid in settings["gpuUuids"]]
        def execute(args, *rest):
            if "curl" in args:
                return '{"status":"Healthy"}'
            self.assertTrue(sampled.wait(2))
            return '{"status":"PASS","ttftSeconds":1,"russianTextPresent":true}'
        report = {"settingsSha256": "same"}
        with patch.dict(OPS["acceptance"].__globals__, {"require_local_engine": Mock(),
                "containers": Mock(return_value={"app": app, "vllm": runtime}),
                "run": execute, "gpu_memory": memory}), patch("platform.system", return_value="Linux"):
            OPS["acceptance"](self.resolved, settings, report, "baseline", None)
        self.assertTrue(report["backendReady"])
        self.assertEqual("PASS", report["inference"]["status"])
        self.assertEqual(1234, report["sampledPeakUsedMiB"][settings["gpuUuids"][0]])
    def test_failed_report_is_written_without_exception_or_secret(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "report.json"
            argv = ["check", "preflight", "--env-file", "unused", "--output", str(output)]
            globals_ = OPS["main"].__globals__
            with patch.object(sys, "argv", argv), \
                    patch.dict(globals_, {"config": Mock(side_effect=RuntimeError("private-marker"))}), \
                    contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(1, OPS["main"]())
            report = output.read_text(encoding="utf-8")
            self.assertNotIn("private-marker", report)
            self.assertEqual("FAIL", json.loads(report)["status"])
            with patch.object(sys, "argv", argv), self.assertRaises(FileExistsError):
                OPS["main"]()


if __name__ == "__main__":
    unittest.main()
