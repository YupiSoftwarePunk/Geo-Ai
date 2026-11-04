"""Executed through stdin inside vLLM, in the backend network namespace. No GPU imports."""

import hashlib
import json
import os
import re
import signal
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path


class ProbeError(Exception):
    pass


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def request(opener, alias, key=None, stream=False, timeout=30):
    body = {"model": alias, "messages": [{"role": "user", "content":
            "Ответь по-русски одним коротким предложением: что такое база данных?"}],
            "stream": stream, "max_tokens": 128, "temperature": 0}
    headers = {"Content-Type": "application/json"}
    if key:
        headers["Authorization"] = "Bearer " + key
    return opener.open(urllib.request.Request("http://127.0.0.1:8000/v1/chat/completions",
                       data=json.dumps(body).encode(), headers=headers), timeout=timeout)


def rejection(opener, alias, key, accepted):
    try:
        with request(opener, alias, key):
            raise ProbeError("negative_request_unexpectedly_succeeded")
    except urllib.error.HTTPError as error:
        status = error.code
        error.close()  # Do not print or retain provider error bodies.
        if status not in accepted:
            raise ProbeError("unexpected_rejection_status") from None
        return status


def read_stream(response, started, clock=time.monotonic):
    pieces, first, finished, done, size = [], None, False, False, 0
    while True:
        line = response.readline(65537)
        if not line:
            break
        size += len(line)
        if len(line) > 65536 or size > 1024 * 1024:
            raise ProbeError("stream_too_large")
        if not line.startswith(b"data:"):
            continue
        data = line[5:].strip()
        if data == b"[DONE]":
            done = True
            break
        event = json.loads(data)
        if "error" in event:
            raise ProbeError("stream_error")
        for choice in event.get("choices", []):
            text = choice.get("delta", {}).get("content")
            if text:
                if not isinstance(text, str):
                    raise ProbeError("invalid_content")
                if first is None:
                    first = clock() - started
                pieces.append(text)
            if choice.get("finish_reason") in ("stop", "length"):
                finished = True
    text = "".join(pieces)
    if not done or not finished or first is None or not re.search("[А-Яа-яЁё]", text):
        raise ProbeError("incomplete_or_non_russian_response")
    return {"ttftSeconds": round(first, 4), "totalSeconds": round(clock() - started, 4),
            "characters": len(text), "russianTextPresent": True,
            "responseSha256": hashlib.sha256(text.encode()).hexdigest()}


def probe(key, alias, deadline):
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    unauthorized = rejection(opener, alias, None, {401, 403})
    invalid_model = rejection(opener, "geo-ai-deliberately-absent-model", key, {400, 404})
    started = time.monotonic()
    with request(opener, alias, key, stream=True, timeout=deadline) as response:
        if response.status != 200:
            raise ProbeError("unexpected_stream_status")
        result = read_stream(response, started)
    return {"status": "PASS", "anonymousStatus": unauthorized, "unknownModelStatus": invalid_model,
            **result}


def main():
    try:
        # SIGALRM is available in the target Linux container. It bounds even a trickling stream.
        deadline = int(os.environ.get("INFERENCE_DEADLINE_SECONDS", "600"))
        if deadline <= 0:
            raise ProbeError("invalid_deadline")
        def expired(*args):
            raise ProbeError("deadline_exceeded")
        signal.signal(signal.SIGALRM, expired)
        signal.alarm(deadline)
        key = Path("/run/secrets/inference_api_key").read_text(encoding="utf-8").rstrip("\r\n")
        if not key or any(ord(c) < 33 or ord(c) > 126 for c in key):
            raise ProbeError("invalid_credential_file")
        result = probe(key, os.environ["VLLM_SERVED_MODEL"], deadline)
        signal.alarm(0)
        print(json.dumps(result))
        return 0
    except Exception:
        # Never propagate exception text, signed URLs, key or provider bodies into the report.
        print(json.dumps({"status": "FAIL", "code": "inference_probe_failed"}))
        return 1


if __name__ == "__main__":
    sys.exit(main())
