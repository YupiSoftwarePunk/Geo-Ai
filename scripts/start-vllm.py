"""Pinned offline runtime launcher and authenticated readiness; no GPU imports."""

import json
import math
import os
import re
import runpy
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def require(condition):
    if not condition:
        raise ValueError("Invalid server configuration")


def credential(path):
    # Never include the path, key, HTTP response or exception text in diagnostics.
    require(path.stat().st_size <= 4096)
    key = path.read_text(encoding="utf-8").rstrip("\r\n")
    require(32 <= len(key) <= 4096 and all(33 <= ord(c) <= 126 for c in key))
    return key


def command(env):
    alias = env.get("VLLM_SERVED_MODEL", "geo-ai-qwen")
    require(re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._:/-]*", alias))
    ids = [env.get("VLLM_GPU_0", ""), env.get("VLLM_GPU_1", "")]
    require(ids[0].lower() != ids[1].lower() and all(re.fullmatch(
        r"GPU-[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}", value) for value in ids))
    context = int(env.get("VLLM_MAX_MODEL_LEN", "4096"))
    sequences = int(env.get("VLLM_MAX_NUM_SEQS", "1"))
    memory = float(env.get("VLLM_GPU_MEMORY_UTILIZATION", "0.85"))
    require(context > 0 and sequences > 0 and math.isfinite(memory) and 0 < memory < 1)
    return ["vllm", "serve", "/models/qwen", "--served-model-name", alias,
            "--host", "127.0.0.1", "--port", "8000", "--tensor-parallel-size", "2",
            "--max-model-len", str(context), "--max-num-seqs", str(sequences),
            "--gpu-memory-utilization", str(memory), "--kv-cache-dtype", "auto",
            "--no-enable-log-requests", "--no-enable-log-outputs", "--disable-uvicorn-access-log"]


def health(key, alias):
    # Ignore proxy environment and prohibit redirects, including credential forwarding.
    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, req, fp, code, msg, headers, newurl):
            return None

    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    for endpoint in ("health", "v1/models"):
        request = urllib.request.Request("http://127.0.0.1:8000/" + endpoint,
                                         headers={"Authorization": "Bearer " + key})
        with opener.open(request, timeout=3) as response:
            require(response.status == 200)
            if endpoint == "v1/models":
                data = json.loads(response.read(1024 * 1024))
                require(any(item.get("id") == alias for item in data.get("data", [])))


def main():
    try:
        key = credential(Path("/run/secrets/inference_api_key"))
        if sys.argv[1:] == ["--health"]:
            health(key, os.environ.get("VLLM_SERVED_MODEL", "geo-ai-qwen"))
            return 0
        require(not sys.argv[1:])
        args = command(os.environ)
        verifier = runpy.run_path(str(ROOT / "scripts/verify-model-lock.py"))
        verifier["verify"](ROOT / "deploy/model.lock.json", Path("/models/qwen"))
        # API key stays out of Compose environment, process argv and startup output.
        os.environ["VLLM_API_KEY"] = key
        os.execvp(args[0], args)
    except Exception:
        print("FAIL: runtime configuration, snapshot or readiness check", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
