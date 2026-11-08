"""Verify DO-03 metadata and optionally the complete offline embedding snapshot."""

import argparse
import json
import re
import runpy
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FILES = runpy.run_path(str(ROOT / "scripts/verify-model-lock.py"))
require = FILES["require"]


def verify(lock_path, snapshot=None):
    lock = json.loads(lock_path.read_text(encoding="utf-8"))
    model, runtime = lock["model"], lock["runtimeCandidate"]
    require(lock["schemaVersion"] == 1, "Unsupported embedding lock")
    require(model["repository"] == "Qwen/Qwen3-Embedding-0.6B"
            and re.fullmatch(r"[0-9a-f]{40}", model["revision"]), "Review model identity")
    require(model["license"] == "Apache-2.0", "Review model license")
    require(model["dimensions"] == 1024 and model["pooling"] == "last-token"
            and model["normalize"] is True and model["quantization"] == "none"
            and model["architecture"] == "Qwen3ForCausalLM"
            and model["artifactDtype"] == "bfloat16"
            and model["maxPositionEmbeddings"] == 32768, "Review embedding contract")
    require(runtime["platform"] == "linux/amd64" and runtime["device"] == "cpu"
            and runtime["dtype"] == "float32", "Review runtime profile")
    require(re.fullmatch(r"sha256:[0-9a-f]{64}", runtime["imageDigest"] or ""), "Pin runtime digest")
    require(re.fullmatch(r"sha256:[0-9a-f]{64}", lock["gateway"]["imageDigest"]), "Pin gateway digest")
    entries = model["files"]
    paths = {entry["path"] for entry in entries}
    require(len(entries) == len(paths) and bool(entries), "Invalid manifest paths")
    required = {"config.json", "1_Pooling/config.json", "README.md", "model.safetensors",
                "tokenizer.json", "tokenizer_config.json", "modules.json", "config_sentence_transformers.json"}
    require(required <= paths, "Incomplete embedding manifest")
    for entry in entries:
        FILES["inside"](lock_path.parent, entry["path"])
        require(type(entry["sizeBytes"]) is int and entry["sizeBytes"] > 0, "Invalid artifact size")
        require(re.fullmatch(r"[0-9a-f]{64}", entry.get("sha256", ""))
                or re.fullmatch(r"[0-9a-f]{40}", entry.get("gitBlobSha1", "")), "Missing artifact hash")
    weights = [entry for entry in entries if entry["path"].endswith(".safetensors")]
    require(len(weights) == 1 and weights[0]["path"] == "model.safetensors"
            and "sha256" in weights[0] and weights[0]["sizeBytes"] == model["weightBytes"], "Invalid weights")
    if snapshot is not None:
        for entry in entries:
            path = FILES["inside"](snapshot, entry["path"])
            require(not any(candidate.is_symlink() for candidate in [path, *path.parents]), "Symlink artifact")
            FILES["verify_file"](path, entry)
        config = json.loads((snapshot / "config.json").read_text(encoding="utf-8"))
        pooling = json.loads((snapshot / "1_Pooling/config.json").read_text(encoding="utf-8"))
        require(config["architectures"] == [model["architecture"]]
                and config["hidden_size"] == model["dimensions"]
                and config["max_position_embeddings"] == model["maxPositionEmbeddings"]
                and config["torch_dtype"] == model["artifactDtype"]
                and "quantization_config" not in config, "Unexpected model configuration")
        require(pooling["word_embedding_dimension"] == model["dimensions"]
                and pooling["pooling_mode_lasttoken"] is True
                and all(value is False for key, value in pooling.items()
                        if key.startswith("pooling_mode_") and key != "pooling_mode_lasttoken"), "Unexpected pooling")
        card = (snapshot / "README.md").read_text(encoding="utf-8")
        require(re.search(r"(?m)^license: apache-2\.0\s*$", card) is not None, "License declaration missing")
    return len(entries)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lock", type=Path, default=ROOT / "deploy/embedding-model.lock.json")
    parser.add_argument("--snapshot", type=Path)
    args = parser.parse_args()
    try:
        count = verify(args.lock, args.snapshot)
        print(f"PASS: {count} embedding artifact entries; runtime execution not tested")
        return 0
    except (ValueError, KeyError, TypeError, OSError):
        print("FAIL: embedding lock or snapshot verification", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
