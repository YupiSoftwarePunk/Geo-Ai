"""DO-03 internal embedding boundary. Linux fork workers; Python standard library only."""

import hashlib
import hmac
import http.client
import json
import math
import os
import signal
import socketserver
import sys
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

ALIAS = "geo-ai-embedding"
DIMENSIONS = 1024
MAX_BODY = 128 * 1024
MAX_RESPONSE = 8 * 1024 * 1024
MAX_BATCH = 4
MAX_TOKENS = 1024
DEADLINE = 60
SECRET = Path("/run/secrets/embedding_api_key")


class Rejected(Exception):
    def __init__(self, status, code):
        self.status, self.code = status, code


class Deadline(TimeoutError):
    pass


def expire(*_):
    raise Deadline()


def credential(path=SECRET):
    if path.stat().st_size > 4096:
        raise ValueError("Invalid embedding credential")
    key = path.read_text(encoding="utf-8").rstrip("\r\n")
    if not 32 <= len(key) <= 4096 or not all(33 <= ord(char) <= 126 for char in key):
        raise ValueError("Invalid embedding credential")
    return key


def inputs(payload):
    if (not isinstance(payload, dict) or set(payload) - {"model", "input", "encoding_format", "dimensions"}
            or payload.get("model") != ALIAS
            or payload.get("encoding_format", "float") != "float"
            or type(payload.get("dimensions", DIMENSIONS)) is not int
            or payload.get("dimensions", DIMENSIONS) != DIMENSIONS):
        raise Rejected(400, "invalid_embedding_request")
    texts = payload.get("input")
    texts = [texts] if isinstance(texts, str) else texts
    if (not isinstance(texts, list) or not 1 <= len(texts) <= MAX_BATCH
            or any(not isinstance(text, str) or not text.strip() for text in texts)):
        raise Rejected(400, "invalid_embedding_input")
    return texts


def upstream(path, payload=None):
    # Fixed loopback destination: no proxy environment, URL input or redirects.
    connection = http.client.HTTPConnection("127.0.0.1", 8081, timeout=3)
    try:
        connection.connect()
        connection.sock.settimeout(DEADLINE)
        body = None if payload is None else json.dumps(payload, ensure_ascii=False).encode("utf-8")
        connection.request("GET" if body is None else "POST", path, body,
                           {"Content-Type": "application/json"})
        response = connection.getresponse()
        if response.status != 200:
            raise Rejected(503 if response.status in (429, 503) else 502, "embedding_unavailable")
        raw = response.read(MAX_RESPONSE + 1)
        if len(raw) > MAX_RESPONSE:
            raise Rejected(502, "invalid_embedding_response")
        try:
            return json.loads(raw) if payload is not None else None
        except (ValueError, UnicodeError):
            raise Rejected(502, "invalid_embedding_response") from None
    finally:
        connection.close()


def embed(payload, call=upstream):
    texts = inputs(payload)
    tokens = call("/tokenize", {"inputs": texts, "add_special_tokens": True})
    if not isinstance(tokens, list) or len(tokens) != len(texts) or any(not isinstance(t, list) for t in tokens):
        raise Rejected(502, "invalid_tokenization_response")
    if any(not 1 <= len(t) <= MAX_TOKENS for t in tokens):
        raise Rejected(413, "embedding_input_too_long")
    vectors = call("/embed", {"inputs": texts, "normalize": True, "truncate": False})
    if not isinstance(vectors, list) or len(vectors) != len(texts):
        raise Rejected(502, "invalid_embedding_response")
    for vector in vectors:
        if (not isinstance(vector, list) or len(vector) != DIMENSIONS
                or any(type(v) not in (int, float) or not abs(v) <= 1.001 for v in vector)):
            raise Rejected(502, "invalid_embedding_response")
        norm = math.sqrt(sum(v * v for v in vector))
        if not math.isfinite(norm) or abs(norm - 1) > 0.001:
            raise Rejected(502, "invalid_embedding_response")
    total = sum(map(len, tokens))
    return {"object": "list", "model": ALIAS,
            "data": [{"object": "embedding", "index": i, "embedding": vector} for i, vector in enumerate(vectors)],
            "usage": {"prompt_tokens": total, "total_tokens": total}}


class Handler(BaseHTTPRequestHandler):
    server_version = "Embedding"

    def log_message(self, *_):
        pass

    def setup(self):
        super().setup()
        self.connection.settimeout(3)

    def send_json(self, status, payload):
        raw = json.dumps(payload, allow_nan=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(raw)
        self.close_connection = True

    def authorized(self):
        # Compare digests to accept only ASCII credentials without type/encoding exceptions.
        values = self.headers.get_all("Authorization", [])
        supplied = values[0] if len(values) == 1 else ""
        return hmac.compare_digest(hashlib.sha256(supplied.encode("utf-8")).digest(),
                                   hashlib.sha256(("Bearer " + self.server.key).encode("ascii")).digest())

    def handle_request(self, post):
        try:
            if not self.authorized():
                raise Rejected(401, "unauthorized")
            if not post and self.path == "/health":
                upstream("/health")
                self.send_json(200, {"status": "ready"})
                return
            if not post or self.path != "/v1/embeddings":
                raise Rejected(404, "not_found")
            lengths = self.headers.get_all("Content-Length", [])
            if self.headers.get("Transfer-Encoding") or len(lengths) != 1 or not lengths[0].isdigit():
                raise Rejected(400, "invalid_content_length")
            length = int(lengths[0])
            if not 1 <= length <= MAX_BODY:
                raise Rejected(413, "embedding_payload_too_large")
            if self.headers.get_content_type() != "application/json":
                raise Rejected(415, "unsupported_media_type")
            raw = self.rfile.read(length)
            if len(raw) != length:
                raise Rejected(400, "incomplete_request")
            self.send_json(200, embed(json.loads(raw), call=upstream))
        except Rejected as error:
            self.send_json(error.status, {"error": {"code": error.code}})
        except (Deadline, TimeoutError):
            self.send_json(504, {"error": {"code": "embedding_timeout"}})
        except (ValueError, UnicodeError):
            self.send_json(400, {"error": {"code": "invalid_json"}})
        except (OSError, http.client.HTTPException):
            self.send_json(502, {"error": {"code": "embedding_unavailable"}})

    def do_GET(self):
        self.handle_request(False)

    def do_POST(self):
        self.handle_request(True)


ForkingBase = getattr(socketserver, "ForkingMixIn", type("PosixOnly", (), {}))


class Server(ForkingBase, HTTPServer):
    max_children = 2
    request_queue_size = 8

    def collect_children(self, *, blocking=False):
        # ForkingMixIn normally blocks when full, delaying overload responses.
        if blocking:
            return super().collect_children(blocking=True)
        for pid in list(self.active_children or ()):
            try:
                if os.waitpid(pid, os.WNOHANG)[0]:
                    self.active_children.discard(pid)
            except ChildProcessError:
                self.active_children.discard(pid)

    def handle_error(self, *_):
        pass  # Never log a provider response, prompt, key or traceback.

    def process_request(self, request, address):
        self.collect_children()
        if len(self.active_children or ()) >= self.max_children:
            request.settimeout(1)
            try:
                request.sendall(b"HTTP/1.0 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")
            finally:
                self.shutdown_request(request)
            return
        super().process_request(request, address)

    def finish_request(self, request, address):
        # This runs in the forked worker: bound all header/body/tokenization/inference I/O together.
        signal.signal(signal.SIGALRM, expire)
        signal.alarm(DEADLINE)
        try:
            super().finish_request(request, address)
        finally:
            signal.alarm(0)


def main():
    try:
        key = credential()
        if sys.argv[1:] == ["--health"]:
            connection = http.client.HTTPConnection("127.0.0.1", 8080, timeout=3)
            try:
                connection.request("GET", "/health", headers={"Authorization": "Bearer " + key})
                return 0 if connection.getresponse().status == 200 else 1
            finally:
                connection.close()
        if sys.argv[1:]:
            raise ValueError()
        if not hasattr(os, "fork"):
            raise ValueError("Linux fork workers required")
        with Server(("0.0.0.0", 8080), Handler) as server:
            server.key = key
            server.serve_forever()
    except Exception:
        print("FAIL: embedding gateway configuration or readiness", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
