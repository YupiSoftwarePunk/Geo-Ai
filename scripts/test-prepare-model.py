"""Test resumable publication using tiny synthetic files and a loopback HTTP server."""

import contextlib
import io
import json
import runpy
import subprocess
import sys
import threading
import unittest
import urllib.error
import urllib.parse
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
PREPARE = runpy.run_path(str(ROOT / "scripts/prepare-model.py"))
FIXTURE = runpy.run_path(str(ROOT / "scripts/test-model-lock.py"))["ModelLockChecks"]


class PreparationChecks(unittest.TestCase):
    def setUp(self):
        FIXTURE.setUp(self)
        self.path.write_text(json.dumps(self.lock), encoding="utf-8")
        self.store = self.root / "store"
        model = self.lock["model"]
        self.parent = self.store / model["repository"].replace("/", "--")
        self.final = self.parent / model["revision"]
        self.stage = self.parent / ("." + model["revision"] + ".partial")
        self.calls = []
        self.behavior = {}
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_GET(self):
                name = urllib.parse.unquote(urllib.parse.urlsplit(self.path).path.lstrip("/"))
                requested = self.headers.get("Range")
                owner.calls.append((name, requested))
                data = (owner.snapshot / name).read_bytes()
                status = owner.behavior.get("status", 200)
                if status != 200:
                    self.send_response(status)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                offset = int(requested.removeprefix("bytes=").removesuffix("-")) if requested else 0
                if owner.behavior.get("ignore_range"):
                    offset = 0
                selected = data[offset:]
                self.send_response(206 if offset else 200)
                self.send_header("Content-Length", str(len(selected)))
                if offset:
                    start = offset + (1 if owner.behavior.get("bad_range") else 0)
                    self.send_header("Content-Range", f"bytes {start}-{len(data)-1}/{len(data)}")
                self.end_headers()
                if owner.behavior.get("truncate") == name:
                    selected = selected[:max(1, len(selected) // 2)]
                if owner.behavior.get("corrupt") == name:
                    selected = bytes([selected[0] ^ 1]) + selected[1:]
                try:
                    self.wfile.write(selected)
                except (BrokenPipeError, ConnectionResetError):
                    pass

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.addCleanup(self.stop_server)

    def stop_server(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=5)

    def open_request(self, request, timeout):
        model = self.lock["model"]
        prefix = "https://huggingface.co/" + model["repository"] + "/resolve/" + model["revision"] + "/"
        self.assertTrue(request.full_url.startswith(prefix))
        name = request.full_url[len(prefix):]
        local = urllib.request.Request(f"http://127.0.0.1:{self.server.server_port}/" + name, headers=dict(request.header_items()))
        return urllib.request.urlopen(local, timeout=timeout)

    def prepare(self, download=True, retries=0, opener=None):
        self.output = io.StringIO()
        with contextlib.redirect_stdout(self.output):
            return PREPARE["prepare"](self.path, self.store, download, opener or self.open_request,
                                      timeout=2, retries=retries, sleep=lambda _: None)

    def interrupt(self):
        self.behavior["truncate"] = "model-00001-of-00004.safetensors"
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertFalse(self.final.exists())
        self.assertTrue((self.stage / ".downloads" / self.behavior["truncate"]).is_file())

    def test_plan_does_not_create_directories_or_contact_network(self):
        self.assertEqual(self.final, self.prepare(download=False))
        self.assertFalse(self.store.exists())
        self.assertEqual([], self.calls)

    def test_complete_then_repeated_preparation_needs_no_network(self):
        self.assertEqual(self.final, self.prepare())
        self.assertFalse(self.stage.exists())
        count = len(self.calls)
        self.prepare()
        self.assertEqual(count, len(self.calls))

    def test_interrupted_transfer_resumes_prefix_and_preserves_verified_files(self):
        self.interrupt()
        part = self.stage / ".downloads/model-00001-of-00004.safetensors"
        retained = part.stat().st_size
        self.behavior.clear()
        before = len(self.calls)
        self.prepare()
        self.assertEqual(("model-00001-of-00004.safetensors", f"bytes={retained}-"), self.calls[before])
        self.assertTrue(self.final.is_dir())

    def test_ignored_range_restarts_instead_of_appending(self):
        self.interrupt()
        self.behavior = {"ignore_range": True}
        self.prepare()
        self.assertTrue(self.final.is_dir())

    def test_wrong_range_never_publishes(self):
        self.interrupt()
        self.behavior = {"bad_range": True}
        with self.assertRaisesRegex(ValueError, "range"):
            self.prepare()
        self.assertFalse(self.final.exists())

    def test_corrupt_download_is_rejected_then_can_be_repaired(self):
        self.behavior["corrupt"] = "model-00001-of-00004.safetensors"
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            self.prepare()
        self.assertFalse(self.final.exists())
        self.behavior.clear()
        self.prepare()

    def test_damaged_published_snapshot_is_not_overwritten(self):
        self.prepare()
        path = self.final / "model-00001-of-00004.safetensors"
        path.write_bytes(b"damaged")
        calls = len(self.calls)
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertEqual(b"damaged", path.read_bytes())
        self.assertEqual(calls, len(self.calls))

    def test_different_manifest_cannot_reuse_partial_directory(self):
        self.interrupt()
        self.lock["model"]["files"][1]["sha256"] = "0" * 64
        self.path.write_text(json.dumps(self.lock), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "different manifest"):
            self.prepare()

    def test_http_errors_are_bounded_and_no_snapshot_is_published(self):
        for status, attempts in ((404, 1), (503, 3)):
            with self.subTest(status=status):
                self.calls.clear()
                self.behavior = {"status": status}
                with self.assertRaises(ValueError):
                    self.prepare(retries=2)
                self.assertEqual(attempts, len(self.calls))
                self.assertFalse(self.final.exists())

    def test_insufficient_disk_stops_before_network(self):
        with patch.object(PREPARE["shutil"], "disk_usage", return_value=type("Disk", (), {"free": 0})()):
            with self.assertRaisesRegex(ValueError, "disk space"):
                self.prepare()
        self.assertEqual([], self.calls)

    def test_second_preparer_is_refused(self):
        self.parent.mkdir(parents=True)
        path = self.parent / ("." + self.lock["model"]["revision"] + ".download.lock")
        with PREPARE["exclusive"](path):
            with self.assertRaisesRegex(ValueError, "Another model preparation"):
                self.prepare()
        self.assertEqual([], self.calls)

    def test_crashed_process_does_not_leave_a_stale_os_lock(self):
        self.parent.mkdir(parents=True)
        lock = self.parent / ("." + self.lock["model"]["revision"] + ".download.lock")
        program = ("import runpy,sys; m=runpy.run_path(sys.argv[1]); "
                   "c=m['exclusive'](m['Path'](sys.argv[2])); c.__enter__(); "
                   "print('locked',flush=True); sys.stdin.read()")
        child = subprocess.Popen([sys.executable, "-c", program, str(ROOT / "scripts/prepare-model.py"), str(lock)],
                                 stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        try:
            self.assertEqual("locked", child.stdout.readline().strip())
            with self.assertRaisesRegex(ValueError, "Another model preparation"):
                self.prepare()
        finally:
            child.terminate()
            child.communicate(timeout=5)
        self.prepare()
        self.assertTrue(self.final.is_dir())

    def test_provider_error_does_not_disclose_signed_url(self):
        def failure(*_, **__):
            raise urllib.error.URLError("https://example.invalid/?token=SIGNED_SECRET")
        with self.assertRaises(ValueError) as error:
            self.prepare(opener=failure)
        self.assertNotIn("SIGNED_SECRET", str(error.exception))

    def test_unapproved_redirect_is_refused(self):
        with self.assertRaisesRegex(ValueError, "approved HTTPS hosts"):
            PREPARE["ModelRedirects"]().redirect_request(None, None, 302, "", {}, "https://example.invalid/model")
        self.assertTrue(PREPARE["allowed_url"]("https://cas-bridge.xethub.hf.co/model?signature=opaque"))
        self.assertFalse(PREPARE["allowed_url"]("https://huggingface.co.example.invalid/model"))


if __name__ == "__main__":
    unittest.main()
