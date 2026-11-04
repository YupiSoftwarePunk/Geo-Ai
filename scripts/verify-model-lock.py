"""Verify DO-02 pins and optionally a downloaded snapshot. No network or GPU access."""

import argparse
import hashlib
import json
import re
import sys
from pathlib import Path, PurePosixPath


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path, algorithm, git_blob=False):
    result = hashlib.new(algorithm)
    if git_blob:
        result.update(f"blob {path.stat().st_size}\0".encode())
    with path.open("rb") as source:
        for block in iter(lambda: source.read(8 * 1024 * 1024), b""):
            result.update(block)
    return result.hexdigest()


def inside(root, name):
    relative = PurePosixPath(name)
    require(not relative.is_absolute() and ".." not in relative.parts
            and "\\" not in name and ":" not in name, "Unsafe artifact path")
    path = root.joinpath(*relative.parts)
    require(path.resolve().is_relative_to(root.resolve()), "Artifact escapes its directory")
    return path


def verify_file(path, entry):
    require(path.is_file(), f"Missing artifact: {entry['path']}")
    require(path.stat().st_size == entry["sizeBytes"], f"Size mismatch: {entry['path']}")
    if "sha256" in entry:
        require(digest(path, "sha256") == entry["sha256"], f"SHA-256 mismatch: {entry['path']}")
    else:
        require(digest(path, "sha1", git_blob=True) == entry["gitBlobSha1"],
                f"Git blob mismatch: {entry['path']}")


def verify(lock_path, snapshot=None):
    lock = json.loads(lock_path.read_text(encoding="utf-8"))
    require(lock["schemaVersion"] == 1, "Unsupported lock schema")
    model, runtime = lock["model"], lock["runtime"]
    require(re.fullmatch(r"[0-9a-f]{40}", model["revision"]), "Full model commit is required")
    require(model["license"] == "Apache-2.0", "Review model license before changing it")
    require(runtime["platform"] == "linux/amd64", "Unexpected deployment platform")
    require(re.fullmatch(r"v\d+\.\d+\.\d+", runtime["version"]), "Stable runtime version is required")
    for field in ("digest", "indexDigest"):
        require(re.fullmatch(r"sha256:[0-9a-f]{64}", runtime[field]), "Runtime digest is required")
    entries = model["files"]
    require(bool(entries), "Artifact manifest is empty")
    paths = [entry["path"] for entry in entries]
    require(len(paths) == len(set(paths)), "Duplicate artifact path")
    for entry in entries:
        inside(lock_path.parent, entry["path"])
        require(type(entry["sizeBytes"]) is int and entry["sizeBytes"] > 0, "Invalid file size")
        require(re.fullmatch(r"[0-9a-f]{64}", entry.get("sha256", ""))
                or re.fullmatch(r"[0-9a-f]{40}", entry.get("gitBlobSha1", "")), "Missing file hash")
    for name in ("LICENSE", "config.json", "tokenizer.json", "tokenizer_config.json",
                 "generation_config.json", "model.safetensors.index.json"):
        require(name in paths, f"Missing manifest entry: {name}")
    weights = [entry for entry in entries if entry["path"].endswith(".safetensors")]
    require(bool(weights) and all("sha256" in entry for entry in weights), "Weights require SHA-256")
    require(sum(entry["sizeBytes"] for entry in weights) == model["weightBytes"], "Weight size mismatch")
    require(type(model["tensorCount"]) is int and model["tensorCount"] > 0, "Invalid tensor count")
    require(model["quantization"]["method"] == "fp8", "Unexpected quantization")
    license_entry = next(entry for entry in entries if entry["path"] == "LICENSE")
    verify_file(inside(lock_path.parent, model["licenseCopy"]), license_entry)
    if snapshot:
        for entry in entries:
            verify_file(inside(snapshot, entry["path"]), entry)
        index = json.loads((snapshot / "model.safetensors.index.json").read_text(encoding="utf-8"))
        require(set(index["weight_map"].values()) == {entry["path"] for entry in weights}, "Shard index mismatch")
        require(len(index["weight_map"]) == model["tensorCount"], "Tensor index mismatch")
        config = json.loads((snapshot / "config.json").read_text(encoding="utf-8"))
        require(config["architectures"] == [model["architecture"]], "Architecture mismatch")
        require(config["quantization_config"]["quant_method"] == model["quantization"]["method"], "Quantization mismatch")
    return len(entries)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lock", type=Path, default=Path(__file__).resolve().parents[1] / "deploy/model.lock.json")
    parser.add_argument("--snapshot", type=Path, help="Optional complete local model snapshot; reads all weights")
    args = parser.parse_args()
    try:
        count = verify(args.lock, args.snapshot)
    except (ValueError, KeyError, TypeError, OSError) as error:
        print(f"FAIL: {error}", file=sys.stderr)
        return 1
    print(f"PASS: pinned metadata and license; {count} manifest entries. "
          + ("Snapshot hashes verified. " if args.snapshot else "Weight files were not read. ")
          + "GPU execution was not tested.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
