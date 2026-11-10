"""DO-03 synthetic artifact, HTTP boundary and Compose checks. No real model needed."""

import contextlib
import hashlib
import http.client
import io
import json
import multiprocessing
import os
import runpy
import subprocess
import tempfile
import threading
import time
import unittest
from http.server import HTTPServer
from pathlib import Path
from unittest.mock import Mock, patch

ROOT = Path(__file__).resolve().parents[1]
VERIFY = runpy.run_path(str(ROOT / "scripts/verify-embedding-model.py"))["verify"]
PREPARE = runpy.run_path(str(ROOT / "scripts/prepare-embedding-model.py"))["prepare"]
GATEWAY = runpy.run_path(str(ROOT / "scripts/embedding-gateway.py"))
REJECTED = GATEWAY["Rejected"]
LOCK = json.loads((ROOT / "deploy/embedding-model.lock.json").read_text(encoding="utf-8"))


class ArtifactChecks(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="embedding-artifacts-")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.snapshot = self.root / "snapshot"
        self.snapshot.mkdir()
        self.lock = json.loads(json.dumps(LOCK))
        contents = {entry["path"]: b"synthetic-data" for entry in self.lock["model"]["files"]}
        contents.update({
            "config.json": json.dumps({"architectures": ["Qwen3ForCausalLM"], "hidden_size": 1024,
                                       "max_position_embeddings": 32768, "torch_dtype": "bfloat16"}).encode(),
            "1_Pooling/config.json": b'{"word_embedding_dimension":1024,"pooling_mode_lasttoken":true,"pooling_mode_mean_tokens":false}',
            "README.md": b"---\nlicense: apache-2.0\n---\nSynthetic model card\n",
        })
        for name, data in contents.items():
            path = self.snapshot / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
            self.seal(name)
        self.lock_path = self.root / "lock.json"
        self.write_lock()

    def seal(self, name):
        entry = next(e for e in self.lock["model"]["files"] if e["path"] == name)
        data = (self.snapshot / name).read_bytes()
        entry.update(sizeBytes=len(data), sha256=hashlib.sha256(data).hexdigest())
        entry.pop("gitBlobSha1", None)
        if name == "model.safetensors":
            self.lock["model"]["weightBytes"] = len(data)

    def write_lock(self):
        self.lock_path.write_text(json.dumps(self.lock), encoding="utf-8")

    def test_complete_snapshot_accepts_all_files(self):
        self.assertEqual(12, VERIFY(self.lock_path, self.snapshot))

    def test_corrupt_or_missing_artifact_is_rejected(self):
        for name in ("model.safetensors", "tokenizer.json", "config.json"):
            path = self.snapshot / name
            original = path.read_bytes()
            with self.subTest(artifact=name):
                path.write_bytes(bytes([original[0] ^ 1]) + original[1:])
                with self.assertRaisesRegex(ValueError, "SHA-256"):
                    VERIFY(self.lock_path, self.snapshot)
                path.unlink()
                with self.assertRaisesRegex(ValueError, "Missing artifact"):
                    VERIFY(self.lock_path, self.snapshot)
                path.write_bytes(original)

    def test_semantically_wrong_config_rejected_even_with_matching_hash(self):
        for name, data in (("config.json", b'{"architectures":["Qwen3ForCausalLM"],"hidden_size":768,"max_position_embeddings":32768,"torch_dtype":"bfloat16"}'),
                           ("1_Pooling/config.json", b'{"word_embedding_dimension":1024,"pooling_mode_lasttoken":false}'),
                           ("README.md", b"---\nlicense: other\n---\n")):
            with self.subTest(artifact=name):
                original = (self.snapshot / name).read_bytes()
                (self.snapshot / name).write_bytes(data)
                self.seal(name)
                self.write_lock()
                with self.assertRaises(ValueError):
                    VERIFY(self.lock_path, self.snapshot)
                (self.snapshot / name).write_bytes(original)
                self.seal(name)

    def test_floating_revision_unsafe_path_and_unpinned_runtime_are_rejected(self):
        for field, value in (("revision", "main"), ("dimensions", 768)):
            with self.subTest(field=field):
                original = self.lock["model"][field]
                self.lock["model"][field] = value
                self.write_lock()
                with self.assertRaises(ValueError):
                    VERIFY(self.lock_path)
                self.lock["model"][field] = original
        self.lock["model"]["files"][0]["path"] = "../escape"
        self.write_lock()
        with self.assertRaisesRegex(ValueError, "Unsafe artifact"):
            VERIFY(self.lock_path)
        self.lock = json.loads(json.dumps(LOCK))
        self.lock["runtimeCandidate"]["imageDigest"] = None
        self.write_lock()
        with self.assertRaisesRegex(ValueError, "Pin runtime"):
            VERIFY(self.lock_path)

    def test_preparation_plan_is_read_only_and_download_publishes_verified_snapshot(self):
        store = self.root / "store"
        seen = []

        def opener(request, timeout):
            prefix = f"https://huggingface.co/{self.lock['model']['repository']}/resolve/{self.lock['model']['revision']}/"
            self.assertTrue(request.full_url.startswith(prefix))
            name = request.full_url[len(prefix):]
            seen.append(name)
            response = io.BytesIO((self.snapshot / name).read_bytes())
            response.status = 200
            response.headers = {}
            return response

        with contextlib.redirect_stdout(io.StringIO()):
            final = PREPARE(self.lock_path, store, opener=opener)
            self.assertFalse(store.exists())
            self.assertEqual([], seen)
            self.assertEqual(final, PREPARE(self.lock_path, store, True, opener, retries=0))
            self.assertEqual(12, VERIFY(self.lock_path, final))
            (final / "model.safetensors").write_bytes(b"corrupt")
            with self.assertRaises(ValueError):
                PREPARE(self.lock_path, store, True, opener, retries=0)
        self.assertEqual(12, len(seen))
        self.assertEqual(b"corrupt", (final / "model.safetensors").read_bytes())


class GatewayChecks(unittest.TestCase):
    def payload(self, texts="Русский текст"):
        return {"model": "geo-ai-embedding", "input": texts}

    def test_single_and_full_batch_preserve_order_and_normalization(self):
        for texts in (["Русский текст"], ["один", "два", "три", "четыре"]):
            with self.subTest(size=len(texts)):
                vectors = [[float(i == j) for j in range(1024)] for i in range(len(texts))]
                call = Mock(side_effect=[[[{"id": 1}]] * len(texts), vectors])
                result = GATEWAY["embed"](self.payload(texts[0] if len(texts) == 1 else texts), call)
                self.assertEqual(vectors, [item["embedding"] for item in result["data"]])
                self.assertEqual(list(range(len(texts))), [item["index"] for item in result["data"]])
                self.assertEqual(len(texts), result["usage"]["total_tokens"])
                self.assertEqual(("/tokenize", {"inputs": texts, "add_special_tokens": True}), call.call_args_list[0].args)
                self.assertEqual(("/embed", {"inputs": texts, "normalize": True, "truncate": False}), call.call_args_list[1].args)

    def test_exact_token_boundary_passes_overflow_never_runs_inference(self):
        for count in (1023, 1024, 1025):
            call = Mock(side_effect=[[[{}] * count], [[1.0] + [0.0] * 1023]])
            with self.subTest(tokens=count):
                if count <= 1024:
                    self.assertEqual(count, GATEWAY["embed"](self.payload(), call)["usage"]["total_tokens"])
                    self.assertEqual(2, call.call_count)
                else:
                    with self.assertRaises(REJECTED) as caught:
                        GATEWAY["embed"](self.payload(), call)
                    self.assertEqual(413, caught.exception.status)
                    self.assertEqual(1, call.call_count)

    def test_invalid_model_batch_and_dimensions_do_not_contact_runtime(self):
        for payload in (None, {}, self.payload([]), self.payload(["x"] * 5), self.payload(["x", 1]),
                        self.payload(" "), {**self.payload(), "model": "other"},
                        {**self.payload(), "dimensions": 768}, {**self.payload(), "dimensions": True},
                        {**self.payload(), "encoding_format": "base64"}, {**self.payload(), "prompt_name": "query"}):
            with self.subTest(payload=payload):
                call = Mock()
                with self.assertRaises(REJECTED):
                    GATEWAY["embed"](payload, call)
                call.assert_not_called()

    def test_wrong_count_dimension_nonfinite_and_unnormalized_vectors_fail(self):
        for vectors in ([], [[0.0] * 768], [[0.0] * 1024], [[float("nan")] + [0.0] * 1023],
                        [[2.0] + [0.0] * 1023], [[True] + [0.0] * 1023]):
            with self.subTest(case=str(vectors)[:30]):
                with self.assertRaises(REJECTED) as caught:
                    GATEWAY["embed"](self.payload(), Mock(side_effect=[[[{}]], vectors]))
                self.assertEqual(502, caught.exception.status)

    def test_invalid_tokenization_shape_never_runs_inference(self):
        for tokens in (None, {}, [], [1], [[], []]):
            with self.subTest(tokens=tokens):
                call = Mock(return_value=tokens)
                with self.assertRaises(REJECTED):
                    GATEWAY["embed"](self.payload(), call)
                self.assertEqual(1, call.call_count)

    def test_secret_validation(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "key"
            for text in ("short", "a" * 32 + "\ninside", "a" * 4097):
                path.write_text(text, encoding="utf-8")
                with self.assertRaises(ValueError):
                    GATEWAY["credential"](path)
            path.write_text("a" * 48 + "\n", encoding="utf-8")
            self.assertEqual("a" * 48, GATEWAY["credential"](path))

    def test_upstream_is_fixed_loopback_and_rejects_redirects_or_bad_json(self):
        globals_ = GATEWAY["upstream"].__globals__
        for status, body, expected in ((200, b'[[{"id":1}]]', [[{"id": 1}]]),
                                        (302, b"private-marker", None), (429, b"private-marker", None),
                                        (200, b"private-marker", None)):
            with self.subTest(status=status, valid=expected is not None):
                response = Mock(status=status)
                response.read.return_value = body
                connection = Mock()
                connection.getresponse.return_value = response
                with patch.object(globals_["http"].client, "HTTPConnection", return_value=connection) as connect:
                    if expected is not None:
                        self.assertEqual(expected, GATEWAY["upstream"]("/tokenize", {"inputs": ["текст"]}))
                    else:
                        with self.assertRaises(REJECTED) as caught:
                            GATEWAY["upstream"]("/tokenize", {"inputs": ["текст"]})
                        self.assertEqual(503 if status == 429 else 502, caught.exception.status)
                        self.assertNotIn("private-marker", str(caught.exception))
                    connect.assert_called_once_with("127.0.0.1", 8081, timeout=3)
                    connection.close.assert_called_once()

    def test_overload_rejects_without_fork_or_wait(self):
        server = GATEWAY["Server"].__new__(GATEWAY["Server"])
        server.active_children = {111, 222}
        server.collect_children = Mock()
        server.shutdown_request = Mock()
        request = Mock()
        server.process_request(request, ("127.0.0.1", 1234))
        self.assertTrue(request.sendall.call_args.args[0].startswith(b"HTTP/1.0 503"))
        server.shutdown_request.assert_called_once_with(request)

    def test_deadline_wraps_entire_worker_lifetime(self):
        server = GATEWAY["Server"].__new__(GATEWAY["Server"])
        globals_ = GATEWAY["Server"].finish_request.__globals__
        signals = Mock(SIGALRM=14)
        with patch.dict(globals_, {"signal": signals}), patch.object(HTTPServer, "finish_request", side_effect=RuntimeError):
            with self.assertRaises(RuntimeError):
                server.finish_request(Mock(), ("127.0.0.1", 1234))
        self.assertEqual([((60,), {}), ((0,), {})], signals.alarm.call_args_list)
        with self.assertRaises(GATEWAY["Deadline"]):
            GATEWAY["expire"]()


class HttpChecks(unittest.TestCase):
    def setUp(self):
        self.server = HTTPServer(("127.0.0.1", 0), GATEWAY["Handler"])
        self.server.key = "test-key-" * 6
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.addCleanup(self.stop)
        self.call = Mock(side_effect=lambda path, payload=None: None if payload is None else (
            [[{}] for _ in payload["inputs"]] if path == "/tokenize" else [[1.0] + [0.0] * 1023 for _ in payload["inputs"]]))
        self.patcher = patch.dict(GATEWAY["Handler"].handle_request.__globals__, {"upstream": self.call})
        self.patcher.start()
        self.addCleanup(self.patcher.stop)

    def stop(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=5)

    def request(self, method="POST", path="/v1/embeddings", body=None, headers=None):
        conn = http.client.HTTPConnection("127.0.0.1", self.server.server_port, timeout=5)
        try:
            conn.request(method, path, body or json.dumps({"model": "geo-ai-embedding", "input": "текст"}),
                         headers if headers is not None else {"Authorization": "Bearer " + self.server.key,
                                                              "Content-Type": "application/json"})
            response = conn.getresponse()
            return response.status, json.loads(response.read())
        finally:
            conn.close()

    def test_authenticated_embedding_and_readiness(self):
        status, result = self.request()
        self.assertEqual(200, status)
        self.assertEqual(1024, len(result["data"][0]["embedding"]))
        self.assertEqual((200, {"status": "ready"}), self.request("GET", "/health"))

    def test_unauthorized_unknown_routes_and_large_payload_never_reach_runtime(self):
        self.assertEqual(401, self.request(headers={})[0])
        self.assertEqual(404, self.request(path="/tokenize")[0])
        self.assertEqual(404, self.request("GET", "/metrics")[0])
        self.assertEqual(413, self.request(body="x" * (128 * 1024 + 1))[0])
        self.call.assert_not_called()

    def test_deadline_and_provider_failures_do_not_leak_details(self):
        for failure, status, code in ((GATEWAY["Deadline"]("private-marker"), 504, "embedding_timeout"),
                                      (OSError("private-marker"), 502, "embedding_unavailable"),
                                      (REJECTED(503, "embedding_unavailable"), 503, "embedding_unavailable")):
            with self.subTest(status=status):
                self.call.side_effect = failure
                self.assertEqual((status, {"error": {"code": code}}), self.request())

    def test_malformed_json_media_type_and_exact_payload_boundary(self):
        self.assertEqual(400, self.request(body="{")[0])
        self.assertEqual(415, self.request(headers={"Authorization": "Bearer " + self.server.key,
                                                   "Content-Type": "text/plain"})[0])
        body = json.dumps({"model": "geo-ai-embedding", "input": "x"})
        body += " " * (128 * 1024 - len(body))
        self.assertEqual(200, self.request(body=body)[0])
        self.assertEqual(413, self.request(body=body + " ")[0])


if hasattr(os, "fork"):
    class LinuxWorkerChecks(unittest.TestCase):
        def setUp(self):
            self.events = multiprocessing.get_context("fork").Queue()
            self.key = "test-key-" * 6
            globals_ = GATEWAY["Server"].finish_request.__globals__

            def call(path, payload=None):
                if payload is None:
                    return None
                if payload["inputs"] == ["slow"]:
                    if path == "/tokenize":
                        self.events.put("started")
                    time.sleep(0.7)
                return [[{}]] if path == "/tokenize" else [[1.0] + [0.0] * 1023]

            self.server = GATEWAY["Server"](("127.0.0.1", 0), GATEWAY["Handler"])
            self.server.key = self.key
            self.port = self.server.server_port
            with patch.dict(globals_, {"upstream": call, "DEADLINE": 1}):
                self.process = multiprocessing.get_context("fork").Process(target=self.server.serve_forever)
                self.process.start()
            self.server.server_close()
            self.addCleanup(self.stop)

        def stop(self):
            self.process.terminate()
            self.process.join(timeout=5)
            self.events.close()
            self.events.join_thread()

        def request(self, text):
            conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=5)
            conn.request("POST", "/v1/embeddings", json.dumps({"model": "geo-ai-embedding", "input": text}),
                         {"Authorization": "Bearer " + self.key, "Content-Type": "application/json"})
            return conn

        def test_actual_alarm_bounds_combined_tokenization_and_inference(self):
            conn = self.request("slow")
            try:
                self.events.get(timeout=3)
                response = conn.getresponse()
                self.assertEqual(504, response.status)
                self.assertEqual({"error": {"code": "embedding_timeout"}}, json.loads(response.read()))
            finally:
                conn.close()
            conn = self.request("fast")
            try:
                response = conn.getresponse()
                self.assertEqual(200, response.status)
                self.assertEqual(1024, len(json.loads(response.read())["data"][0]["embedding"]))
            finally:
                conn.close()

        def test_actual_two_worker_limit_rejects_third_request(self):
            connections = []
            try:
                for _ in range(2):
                    connections.append(self.request("slow"))
                    self.assertEqual("started", self.events.get(timeout=3))
                connections.append(self.request("fast"))
                response = connections[-1].getresponse()
                self.assertEqual(503, response.status)
                response.read()
                for conn in connections[:2]:
                    response = conn.getresponse()
                    self.assertEqual(504, response.status)
                    response.read()
            finally:
                for conn in connections:
                    conn.close()


class ComposeChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory(prefix="embedding-compose-")
        cls.addClassCleanup(cls.temp.cleanup)
        directory = Path(cls.temp.name)
        env_file = directory / "server.env"
        env_file.write_text("\n".join([
            f"MODEL_SNAPSHOT_DIRECTORY={directory.as_posix()}",
            f"EMBEDDING_SNAPSHOT_DIRECTORY={directory.as_posix()}",
            "TEI_QDRANT_COLLECTION=isolated-embedding-test",
            f"SECRETS_DIR={directory.as_posix()}", f"TLS_DIRECTORY={directory.as_posix()}",
            "VLLM_GPU_0=GPU-11111111-1111-1111-1111-111111111111",
            "VLLM_GPU_1=GPU-22222222-2222-2222-2222-222222222222",
        ]), encoding="utf-8")
        env = {key: value for key, value in os.environ.items() if not key.startswith(("VLLM_", "MODEL_", "EMBEDDING_", "TEI_", "SECRETS_", "TLS_", "INFERENCE_", "OLLAMA_"))}
        result = subprocess.run(["docker", "compose", "--env-file", str(env_file), "-f", "compose.yaml",
                                 "-f", "deploy/compose.vllm.yaml", "-f", "deploy/compose.embedding.yaml",
                                 "config", "--format", "json"], cwd=ROOT, env=env, capture_output=True, text=True, timeout=30)
        if result.returncode:
            raise RuntimeError("Compose configuration failed: " + result.stderr)
        cls.config = json.loads(result.stdout)

    def test_private_network_no_gpu_or_published_ports(self):
        services = self.config["services"]
        self.assertTrue(self.config["networks"]["embedding"]["internal"])
        self.assertEqual({"embedding"}, set(services["embedding"]["networks"]))
        self.assertEqual("service:embedding", services["embedding-runtime"]["network_mode"])
        self.assertEqual("none", services["embedding-verify"]["network_mode"])
        members = {name for name, service in services.items() if "embedding" in service.get("networks", {})}
        self.assertEqual({"app", "embedding"}, members)
        for name in ("app", "embedding", "embedding-runtime", "embedding-verify"):
            self.assertFalse(services[name].get("ports"), name)
            self.assertFalse(services[name].get("gpus"), name)
        self.assertEqual("false", services["app"]["environment"]["START_LOCAL_SERVICES"])
        app_env = services["app"]["environment"]
        self.assertEqual("openai", app_env["EMBEDDING_PROVIDER"])
        self.assertEqual("http://embedding:8080/v1/", app_env["EMBEDDING_BASE_URL"])
        self.assertEqual("geo-ai-embedding", app_env["EMBEDDING_MODEL"])
        self.assertEqual("/run/secrets/embedding_api_key", app_env["EMBEDDING_API_KEY_FILE"])
        self.assertEqual("1024", app_env["EMBEDDING_DIMENSIONS"])
        self.assertEqual("4", app_env["EMBEDDING_BATCH_SIZE"])
        self.assertEqual("isolated-embedding-test", app_env["QDRANT_COLLECTION"])

    def test_pins_limits_snapshot_and_restart_are_preserved(self):
        services = self.config["services"]
        runtime = services["embedding-runtime"]
        self.assertEqual(LOCK["runtimeCandidate"]["repository"] + "@" + LOCK["runtimeCandidate"]["imageDigest"], runtime["image"])
        for name, memory in (("embedding-runtime", 8 * 1024 ** 3), ("embedding", 256 * 1024 ** 2)):
            service = services[name]
            self.assertEqual(memory, int(service["mem_limit"]))
            self.assertEqual(memory, int(service["memswap_limit"]))
            self.assertEqual("unless-stopped", service["restart"])
            self.assertTrue(service["read_only"])
        for flag, value in (("--hostname", "127.0.0.1"), ("--max-client-batch-size", "4"), ("--max-batch-tokens", "4096"), ("--dtype", "float32")):
            self.assertEqual(value, runtime["command"][runtime["command"].index(flag) + 1])
        self.assertEqual("service_completed_successfully", services["embedding"]["depends_on"]["embedding-verify"]["condition"])
        for mount in runtime["volumes"]:
            self.assertTrue(mount["read_only"])
            self.assertFalse(mount["bind"]["create_host_path"])
        secrets = services["embedding"]["secrets"]
        self.assertEqual(["embedding_api_key"], [item["source"] for item in secrets])
        self.assertEqual("embedding_api_key", secrets[0]["target"].removeprefix("/run/secrets/"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
