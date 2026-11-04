"""Prepare a pinned public Qwen snapshot on the server. Requires --download for network access."""

import argparse
import contextlib
import hashlib
import http.client
import json
import math
import os
import re
import runpy
import shutil
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CHECKS = runpy.run_path(str(ROOT / "scripts/verify-model-lock.py"))
STATE = ".artifact-state.json"
PARTS = ".downloads"


def safe_path(root, name):
    path = CHECKS["inside"](root, name)
    for candidate in [path, *path.parents]:
        if candidate == root.parent:
            break
        CHECKS["require"](not candidate.is_symlink(), "Symlinks are not accepted in managed snapshot paths")
    return path


def allowed_url(url):
    parsed = urllib.parse.urlsplit(url)
    host = parsed.hostname or ""
    return (parsed.scheme == "https" and not parsed.username and not parsed.password
            and parsed.port in (None, 443)
            and (host in ("huggingface.co", "hf.co")
                 or host.endswith(".huggingface.co") or host.endswith(".hf.co")))


class ModelRedirects(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, new_url):
        if not allowed_url(new_url):
            raise ValueError("Model download redirect is outside the approved HTTPS hosts")
        return super().redirect_request(request, response, code, message, headers, new_url)


@contextlib.contextmanager
def exclusive(path):
    # OS locks are released on process exit, including a crash. Keep the lock inode for other waiters.
    with path.open("a+b") as handle:
        if handle.tell() == 0:
            handle.write(b"0")
            handle.flush()
        handle.seek(0)
        try:
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            raise ValueError("Another model preparation owns this revision") from None
        try:
            yield
        finally:
            handle.seek(0)
            if os.name == "nt":
                msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)
            else:
                fcntl.flock(handle.fileno(), fcntl.LOCK_UN)


def valid_file(path, entry):
    if not path.exists():
        return False
    try:
        CHECKS["verify_file"](path, entry)
        return True
    except ValueError:
        return False


def write_state(directory, state):
    temporary = safe_path(directory, STATE + ".tmp")
    with temporary.open("w", encoding="utf-8", newline="\n") as target:
        json.dump(state, target, sort_keys=True, indent=2)
        target.write("\n")
        target.flush()
        os.fsync(target.fileno())
    os.replace(temporary, safe_path(directory, STATE))


def transfer(url, part, entry, opener, timeout):
    size = entry["sizeBytes"]
    offset = part.stat().st_size if part.exists() else 0
    if offset >= size:
        # A full valid part is promoted before this call; an invalid/oversized part restarts.
        with part.open("wb"):
            pass
        offset = 0
    headers = {"Accept-Encoding": "identity", "User-Agent": "Geo-AI-model-preparation/1"}
    if offset:
        headers["Range"] = f"bytes={offset}-"
    request = urllib.request.Request(url, headers=headers)
    with opener(request, timeout=timeout) as response:
        status = response.status
        CHECKS["require"](status in (200, 206), "Unexpected download response status")
        CHECKS["require"](response.headers.get("Content-Encoding", "identity") == "identity", "Encoded download is not supported")
        if status == 206:
            match = re.fullmatch(r"bytes (\d+)-(\d+)/(\d+)", response.headers.get("Content-Range", ""))
            CHECKS["require"](match is not None, "Missing or invalid download Content-Range")
            start, end, total = map(int, match.groups())
            CHECKS["require"](start == offset and start <= end < total == size, "Download range does not match the pinned file")
            expected = end - start + 1
        else:
            # A server may ignore Range. Never append a full response to the existing prefix.
            offset, expected = 0, size
        length = response.headers.get("Content-Length")
        CHECKS["require"](length is None or length == str(expected), "Unexpected download Content-Length")
        received = 0
        with part.open("ab" if offset else "wb") as target:
            while True:
                block = response.read(min(1024 * 1024, expected - received + 1))
                if not block:
                    break
                CHECKS["require"](received + len(block) <= expected, "Download exceeds the pinned file size")
                target.write(block)
                received += len(block)
            target.flush()
            os.fsync(target.fileno())
        if received != expected or offset + received != size:
            raise ConnectionError("Model download ended before the pinned size")


def download_file(url, part, entry, opener, timeout, retries, sleep):
    for attempt in range(retries + 1):
        if valid_file(part, entry):
            return
        try:
            transfer(url, part, entry, opener, timeout)
            CHECKS["verify_file"](part, entry)
            return
        except urllib.error.HTTPError as error:
            retry = error.code in (408, 429, 500, 502, 503, 504)
            error.close()
            if not retry:
                raise ValueError(f"Model download was rejected with HTTP {error.code}") from None
        except (urllib.error.URLError, OSError, http.client.HTTPException):
            pass  # Do not expose signed CDN URLs or provider diagnostics.
        if attempt == retries:
            raise ValueError("Model download interrupted; rerun the same command to resume") from None
        sleep(min(2 ** attempt, 10))


def prepare(lock_path, directory, download=False, opener=None, timeout=60, retries=3, sleep=time.sleep):
    CHECKS["verify"](lock_path)
    model = json.loads(lock_path.read_text(encoding="utf-8"))["model"]
    CHECKS["require"](re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*", model["repository"]), "Invalid model repository")
    CHECKS["require"](directory.is_absolute() and not directory.resolve().is_relative_to(ROOT), "Use an absolute artifact directory outside the Git checkout")
    CHECKS["require"](math.isfinite(timeout) and timeout > 0 and 0 <= retries <= 10, "Invalid timeout or retry count")
    for entry in model["files"]:
        CHECKS["require"](entry["path"].split("/")[0] not in (STATE, STATE + ".tmp", PARTS), "Reserved artifact filename")
    parent = safe_path(directory, model["repository"].replace("/", "--"))
    final = safe_path(parent, model["revision"])
    print(f"Snapshot: {final}")
    print(f"Pinned files: {len(model['files'])}; total bytes: {sum(entry['sizeBytes'] for entry in model['files'])}")
    if not download:
        print("PLAN ONLY: no directories created and no network access. Add --download on the server.")
        return final
    parent.mkdir(parents=True, exist_ok=True, mode=0o750)
    with exclusive(safe_path(parent, "." + model["revision"] + ".download.lock")):
        if final.exists():
            CHECKS["verify"](lock_path, final)
            print("READY: existing snapshot fully verified; no downloads.")
            return final
        stage = safe_path(parent, "." + model["revision"] + ".partial")
        stage.mkdir(exist_ok=True, mode=0o750)
        fingerprint = hashlib.sha256(json.dumps(model, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
        state = {"repository": model["repository"], "revision": model["revision"], "manifestSha256": fingerprint}
        marker = safe_path(stage, STATE)
        if marker.exists():
            CHECKS["require"](json.loads(marker.read_text(encoding="utf-8")) == state, "Partial snapshot belongs to a different manifest")
        else:
            CHECKS["require"](not any(stage.iterdir()), "Refusing an unrecognized partial directory")
            write_state(stage, state)
        parts = safe_path(stage, PARTS)
        parts.mkdir(exist_ok=True, mode=0o750)
        remaining = 0
        for entry in model["files"]:
            if not valid_file(safe_path(stage, entry["path"]), entry):
                part = safe_path(parts, entry["path"])
                retained = part.stat().st_size if part.exists() else 0
                remaining += max(0, entry["sizeBytes"] - retained)
        CHECKS["require"](shutil.disk_usage(stage).free >= remaining, "Insufficient free disk space for the snapshot")
        if opener is None:
            opener = urllib.request.build_opener(ModelRedirects()).open
        base = "https://huggingface.co/" + model["repository"] + "/resolve/" + model["revision"] + "/"
        for entry in model["files"]:
            target = safe_path(stage, entry["path"])
            if valid_file(target, entry):
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            part = safe_path(parts, entry["path"])
            part.parent.mkdir(parents=True, exist_ok=True)
            print("Downloading/resuming: " + entry["path"], flush=True)
            download_file(base + urllib.parse.quote(entry["path"], safe="/"), part, entry, opener, timeout, retries, sleep)
            os.replace(part, target)
            print("Verified: " + entry["path"])
        CHECKS["verify"](lock_path, stage)
        # Same-parent rename publishes the revision only after every file and the tensor index pass.
        stage.rename(final)
        print("READY: complete snapshot verified and published. GPU execution was not tested.")
        return final


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lock", type=Path, default=ROOT / "deploy/model.lock.json")
    parser.add_argument("--directory", type=Path, required=True)
    parser.add_argument("--download", action="store_true")
    parser.add_argument("--timeout-seconds", type=float, default=60)
    parser.add_argument("--retries", type=int, default=3)
    args = parser.parse_args()
    try:
        prepare(args.lock, args.directory, args.download, timeout=args.timeout_seconds, retries=args.retries)
    except (ValueError, KeyError, TypeError, OSError, KeyboardInterrupt):
        print("FAIL: snapshot preparation incomplete. Check the lock, storage and network; rerun to resume. "
              "An existing published snapshot is never overwritten.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
