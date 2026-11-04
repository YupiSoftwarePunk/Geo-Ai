"""Exercise artifact integrity checks using tiny disposable files, never real weights."""

import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VERIFIER = ROOT / "scripts/verify-model-lock.py"


class ModelLockChecks(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="geo-ai-artifact-check-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.snapshot = self.root / "snapshot"
        self.snapshot.mkdir()
        self.lock = json.loads((ROOT / "deploy/model.lock.json").read_text(encoding="utf-8"))
        model = self.lock["model"]
        weights = [entry["path"] for entry in model["files"] if entry["path"].endswith(".safetensors")]
        index = {"weight_map": {f"test_tensor_{n}": name for n, name in enumerate(weights)}}
        config = {"architectures": [model["architecture"]], "quantization_config": {"quant_method": "fp8"}}
        for entry in model["files"]:
            name = entry["path"]
            content = ("synthetic artifact " + name).encode()
            if name == "LICENSE":
                content = (ROOT / "deploy" / model["licenseCopy"]).read_bytes()
            elif name == "config.json":
                content = json.dumps(config).encode()
            elif name == "model.safetensors.index.json":
                content = json.dumps(index).encode()
            (self.snapshot / name).write_bytes(content)
            entry["sizeBytes"] = len(content)
            if "sha256" in entry:
                entry["sha256"] = hashlib.sha256(content).hexdigest()
            if "gitBlobSha1" in entry:
                entry["gitBlobSha1"] = hashlib.sha1(f"blob {len(content)}\0".encode() + content).hexdigest()
        model["weightBytes"] = sum(entry["sizeBytes"] for entry in model["files"] if entry["path"] in weights)
        model["tensorCount"] = len(weights)
        shutil.copyfile(self.snapshot / "LICENSE", self.root / model["licenseCopy"])
        self.path = self.root / "model.lock.json"

    def check_result(self, expected):
        self.path.write_text(json.dumps(self.lock), encoding="utf-8")
        result = subprocess.run([sys.executable, str(VERIFIER), "--lock", str(self.path),
                                 "--snapshot", str(self.snapshot)], capture_output=True, text=True)
        self.assertEqual(expected, result.returncode, result.stdout + result.stderr)

    def test_complete_snapshot(self):
        self.check_result(0)

    def test_corrupt_weights_same_size(self):
        path = self.snapshot / "model-00001-of-00004.safetensors"
        content = path.read_bytes()
        path.write_bytes(bytes([content[0] ^ 1]) + content[1:])
        self.check_result(1)

    def test_corrupt_git_blob_same_size(self):
        path = self.snapshot / "vocab.json"
        content = path.read_bytes()
        path.write_bytes(bytes([content[0] ^ 1]) + content[1:])
        self.check_result(1)

    def test_missing_shard(self):
        (self.snapshot / "model-00001-of-00004.safetensors").unlink()
        self.check_result(1)

    def test_floating_revision(self):
        self.lock["model"]["revision"] = "main"
        self.check_result(1)

    def test_license_copy_mismatch(self):
        (self.root / self.lock["model"]["licenseCopy"]).write_bytes(b"incorrect license")
        self.check_result(1)

    def test_manifest_path_traversal(self):
        self.lock["model"]["files"][0]["path"] = "../outside"
        self.check_result(1)


if __name__ == "__main__":
    unittest.main()
