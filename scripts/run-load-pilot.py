"""Run a bounded Doc Reader load profile against an isolated test deployment."""

import argparse
import collections
import concurrent.futures
import csv
import datetime
import hashlib
import http.client
import http.cookiejar
import json
import math
import re
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path


class PilotError(Exception):
    pass


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def error_code(value, fallback):
    code = value.get("code") if isinstance(value, dict) else None
    return code if isinstance(code, str) and re.fullmatch(r"[a-z][a-z0-9_]{0,63}", code) else fallback


class Session:
    def __init__(self, url, timeout):
        self.url = url.rstrip("/")
        self.timeout = timeout
        self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect(),
                                                  urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.csrf = None

    def open(self, path, *, method="GET", body=None, stream=False):
        headers = {"Accept": "application/x-ndjson" if stream else "application/json"}
        if method != "GET" and self.csrf:
            headers["X-CSRF-TOKEN"] = self.csrf
        data = None
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if stream:
            headers["Idempotency-Key"] = str(uuid.uuid4())
        request = urllib.request.Request(self.url + path, data=data, headers=headers, method=method)
        return self.opener.open(request, timeout=self.timeout)

    def json(self, path, *, method="GET", body=None, expected=200):
        try:
            with self.open(path, method=method, body=body) as response:
                if response.status != expected:
                    raise PilotError(f"setup_http_{response.status}")
                return json.load(response)
        except urllib.error.HTTPError as error:
            error.close()
            raise PilotError(f"setup_http_{error.code}") from None

    def login(self, username, password):
        self.csrf = self.json("/api/auth/csrf")["token"]
        self.json("/api/auth/login", method="POST", body={"username": username, "password": password})
        self.csrf = self.json("/api/auth/csrf")["token"]


def send_message(session, chat_id, body, epoch):
    started = time.monotonic()
    result = {"startedSeconds": round(started - epoch, 4), "firstChunkSeconds": None,
              "httpStatus": None, "result": "incomplete_stream"}
    try:
        with session.open(f"/api/chats/{chat_id}/messages", method="POST", body=body, stream=True) as response:
            result["httpStatus"] = response.status
            if response.headers.get_content_type() != "application/x-ndjson":
                raise PilotError("unexpected_content_type")
            received = 0
            while line := response.readline(1048577):
                received += len(line)
                if len(line) > 1048576 or received > 4194304:
                    raise PilotError("stream_size_limit")
                if time.monotonic() - started > session.timeout:
                    raise PilotError("client_deadline")
                event = json.loads(line)
                if event["type"] == "delta" and event.get("content") and result["firstChunkSeconds"] is None:
                    result["firstChunkSeconds"] = round(time.monotonic() - started, 4)
                elif event["type"] == "completed":
                    message = event["message"]
                    result["usedDocuments"] = message.get("usedDocuments") is True
                    result["result"] = "completed" if result["firstChunkSeconds"] is not None else "missing_delta"
                    break
                elif event["type"] == "error":
                    result["result"] = error_code(event.get("error"), "stream_error")
                    break
    except urllib.error.HTTPError as error:
        result["httpStatus"] = error.code
        with error:
            try:
                result["result"] = error_code(json.loads(error.read(65536)), "http_error")
            except (ValueError, OSError):
                result["result"] = "http_error"
    except PilotError as error:
        result["result"] = str(error)
    except (KeyError, TypeError, ValueError, AttributeError):
        result["result"] = "invalid_stream"
    except (OSError, EOFError, http.client.HTTPException):
        result["result"] = "transport_error"
    result["totalSeconds"] = round(time.monotonic() - started, 4)
    return result


def gpu_sample():
    try:
        result = subprocess.run(["nvidia-smi", "--query-gpu=index,name,memory.used,memory.total,utilization.gpu,driver_version",
                                 "--format=csv,noheader,nounits"], capture_output=True, text=True, check=True, timeout=3)
        return [{"index": int(index), "name": name.strip(), "usedMiB": int(used), "totalMiB": int(total),
                 "utilizationPercent": int(util), "driver": driver.strip()}
                for index, name, used, total, util, driver in csv.reader(result.stdout.splitlines())]
    except (OSError, ValueError, subprocess.SubprocessError):
        return None


def sample(session, started, stop, samples):
    while not stop.is_set():
        reading = {"gpu": gpu_sample(), "indexing": None}
        try:
            status = session.json("/api/admin/status")
            if all(type(status.get(key)) is int for key in ("queuedJobs", "processingJobs")):
                reading["indexing"] = {"queued": status["queuedJobs"], "processing": status["processingJobs"]}
        except (PilotError, ValueError, OSError):
            pass
        reading["atSeconds"] = round(time.monotonic() - started, 4)
        samples.append(reading)
        stop.wait(1)


def refresh(session, documents, source):
    jobs = []
    errors = collections.Counter()
    for document in documents:
        path = f"/api/admin/documents/{document}/refresh?knowledgeSourceId={source}"
        try:
            job = session.json(path, method="POST", expected=202)
            jobs.append(str(uuid.UUID(job["id"])))
        except PilotError as error:
            errors[str(error)] += 1
        except (OSError, ValueError, KeyError, TypeError):
            errors["enqueue_transport_or_protocol_error"] += 1
    return jobs, dict(errors)


def finish_jobs(session, jobs, timeout):
    outstanding = set(jobs)
    counts = collections.Counter()
    failures = collections.Counter()
    deadline = time.monotonic() + timeout
    while outstanding and time.monotonic() < deadline:
        for job in list(outstanding):
            response = session.json(f"/api/jobs/{job}")
            status = response["status"]
            if status in {"succeeded", "succeeded_with_warnings", "failed"}:
                outstanding.remove(job)
                counts[status] += 1
                if status == "failed":
                    failures[error_code(response.get("failure"), "unknown_indexing_error")] += 1
        if outstanding:
            time.sleep(1)
    if outstanding:
        counts["unfinished"] = len(outstanding)
    return dict(counts), dict(failures)


def distribution(values):
    values = sorted(value for value in values if value is not None)
    if not values:
        return {"count": 0, "p50": None, "p95": None, "max": None}
    return {"count": len(values), "p50": values[math.ceil(len(values) * 0.5) - 1],
            "p95": values[math.ceil(len(values) * 0.95) - 1], "max": values[-1]}


def run(session, operator, profile, raw):
    count, concurrency = profile["requests"], profile["concurrency"]
    prompts = profile["prompts"]
    documents = [str(uuid.UUID(value)) for value in profile.get("refreshDocumentIds", [])]
    source = str(uuid.UUID(profile["knowledgeSourceId"])) if documents else None
    if (type(count) is not int or type(concurrency) is not int or not 1 <= concurrency <= count
            or not prompts or not isinstance(prompts, list) or any(not isinstance(p, str) or not p.strip() for p in prompts)
            or len(set(documents)) != len(documents) or type(profile["useDocuments"]) is not bool):
        raise PilotError("invalid_profile")
    chats = [str(uuid.UUID(session.json("/api/chats", method="POST", body={"title": "DO-11 pilot"},
                                       expected=201)["id"])) for _ in range(count)]
    samples = []
    stop = threading.Event()
    started_utc = datetime.datetime.now(datetime.timezone.utc).isoformat()
    started = time.monotonic()
    monitor = Session(operator.url, min(operator.timeout, 4))
    monitor.opener = operator.opener
    sampler = threading.Thread(target=sample, args=(monitor, started, stop, samples))
    sampler.start()
    try:
        with (concurrent.futures.ThreadPoolExecutor(max_workers=concurrency) as pool,
              concurrent.futures.ThreadPoolExecutor(max_workers=1) as background):
            indexing = background.submit(refresh, operator, documents, source) if documents else None
            requests = []
            for index, chat in enumerate(chats):
                body = {"prompt": prompts[index % len(prompts)], "useDocuments": profile["useDocuments"]}
                if "contextTokens" in profile:
                    body["contextTokens"] = profile["contextTokens"]
                requests.append(pool.submit(send_message, session, chat, body, started))
            results = [request.result() for request in requests]
            elapsed = time.monotonic() - started
            jobs, indexing_errors = indexing.result() if indexing else ([], {})
    finally:
        stop.set()
        sampler.join()
    completed = [result for result in results if result["result"] == "completed"]
    job_counts, job_failures = finish_jobs(operator, jobs, operator.timeout)
    overlap = any(reading["indexing"] and any(reading["indexing"].values()) and
                  any(request["startedSeconds"] <= reading["atSeconds"] <=
                      request["startedSeconds"] + request["totalSeconds"] for request in results)
                  for reading in samples)
    return {"startedUtc": started_utc, "profileSha256": hashlib.sha256(raw).hexdigest(),
            "requests": count, "concurrency": concurrency,
            "useDocuments": profile["useDocuments"], "indexingJobs": len(jobs), "indexingResults": job_counts,
            "indexingFailures": job_failures, "indexingEnqueueErrors": indexing_errors,
            "indexingOverlapObserved": overlap,
            "durationSeconds": round(elapsed, 4),
            "completedPerSecond": round(len(completed) / elapsed, 4),
            "groundedCompletions": sum(row["usedDocuments"] for row in completed),
            "outcomes": dict(collections.Counter(row["result"] for row in results)),
            "firstChunkSeconds": distribution([row["firstChunkSeconds"] for row in completed]),
            "totalSeconds": distribution([row["totalSeconds"] for row in completed]),
            "samples": samples, "requestResults": results}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base-url", required=True)
    parser.add_argument("--username", required=True)
    parser.add_argument("--password-file", type=Path, required=True)
    parser.add_argument("--operator-username")
    parser.add_argument("--operator-password-file", type=Path)
    parser.add_argument("--profile", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=120)
    args = parser.parse_args()
    try:
        target = urllib.parse.urlsplit(args.base_url)
        if (not target.hostname or target.username or target.password or target.query or target.fragment
                or not (target.scheme == "https" or target.scheme == "http" and target.hostname in {"127.0.0.1", "::1", "localhost"})
                or args.timeout <= 0):
            raise PilotError("invalid_endpoint_or_timeout")
        if bool(args.operator_username) != bool(args.operator_password_file):
            raise PilotError("incomplete_operator_credentials")
        raw = args.profile.read_bytes()
        profile = json.loads(raw)
        session = Session(args.base_url, args.timeout)
        session.login(args.username, args.password_file.read_text(encoding="utf-8").rstrip("\r\n"))
        operator = session
        if args.operator_username:
            operator = Session(args.base_url, args.timeout)
            operator.login(args.operator_username,
                           args.operator_password_file.read_text(encoding="utf-8").rstrip("\r\n"))
        print(json.dumps(run(session, operator, profile, raw), indent=2))
        return 0
    except PilotError as error:
        print(json.dumps({"error": str(error)}), file=sys.stderr)
    except (OSError, ValueError, TypeError, KeyError, AttributeError):
        print(json.dumps({"error": "pilot_configuration_or_transport_failed"}), file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
