"""DO-02 Linux host preflight/acceptance. Never starts, pulls or restarts services."""

import argparse
import csv
import hashlib
import io
import json
import os
import platform
import runpy
import shutil
import subprocess
import sys
import threading
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LAUNCHER = runpy.run_path(str(ROOT / "scripts/start-vllm.py"))


class CheckError(Exception):
    pass


def require(condition, code):
    if not condition:
        raise CheckError(code)


def run(args, timeout=30, stdin=None):
    try:
        result = subprocess.run(args, cwd=ROOT, input=stdin, capture_output=True,
                                text=True, timeout=timeout)
        require(result.returncode == 0, "command_failed")
        return result.stdout
    except (OSError, subprocess.SubprocessError):
        raise CheckError("command_unavailable_or_timed_out") from None


def gpu_memory():
    fields = ["uuid", "name", "driver_version", "memory.total", "memory.used", "utilization.gpu"]
    output = run(["nvidia-smi", "--query-gpu=" + ",".join(fields), "--format=csv,noheader,nounits"], 10)
    rows = []
    for row in csv.reader(io.StringIO(output)):
        require(len(row) == len(fields), "invalid_gpu_inventory")
        rows.append(dict(zip(fields, [value.strip() for value in row])))
    require(bool(rows), "no_gpu")
    return rows


def config(env_file):
    # Ignore shell overrides; the supplied env file is the deployment's source of truth.
    env = {key: value for key, value in os.environ.items() if key in (
        "PATH", "HOME", "USER", "DOCKER_HOST", "DOCKER_CONTEXT", "DOCKER_CONFIG",
        "DOCKER_CERT_PATH", "DOCKER_TLS_VERIFY", "SYSTEMROOT", "TEMP", "TMP")}
    base = ["docker", "compose", "--env-file", str(env_file), "-f", "compose.yaml",
            "-f", "deploy/compose.vllm.yaml"]
    result = subprocess.run(base + ["config", "--format", "json"], cwd=ROOT, env=env,
                            capture_output=True, text=True, timeout=30)
    require(result.returncode == 0, "compose_config_failed")
    return json.loads(result.stdout)


def selected_settings(resolved):
    services = resolved["services"]
    runtime, app = services["vllm"], services["app"]
    env, api_env = runtime["environment"], app["environment"]
    LAUNCHER["command"](env)
    require(api_env["INFERENCE_MODEL"] == env["VLLM_SERVED_MODEL"] and
            api_env["INFERENCE_CONTEXT_LENGTH"] == env["VLLM_MAX_MODEL_LEN"], "model_context_mismatch")
    require(api_env["START_LOCAL_SERVICES"] == "false" and not app.get("gpus") and
            not app.get("ports") and not runtime.get("ports") and
            runtime["network_mode"] == "service:app", "unsafe_network_or_gpu_config")
    require("egress" not in app["networks"] and all(
        resolved["networks"][name].get("internal") for name in app["networks"]), "noninternal_network")
    mount = next(v for v in runtime["volumes"] if v["target"] == "/models/qwen")
    require(mount["read_only"] and not mount["bind"]["create_host_path"], "unsafe_snapshot_mount")
    # Only these non-secret fields may be recorded; never serialize full Compose or inspect.
    return {"image": runtime["image"], "alias": env["VLLM_SERVED_MODEL"],
            "context": env["VLLM_MAX_MODEL_LEN"], "maxSequences": env["VLLM_MAX_NUM_SEQS"],
            "gpuMemoryUtilization": env["VLLM_GPU_MEMORY_UTILIZATION"],
            "gpuUuids": [env["VLLM_GPU_0"], env["VLLM_GPU_1"]],
            "snapshot": mount["source"], "shmSize": runtime["shm_size"],
            "deadlineSeconds": api_env["INFERENCE_DEADLINE_SECONDS"]}


def fingerprint(settings):
    return hashlib.sha256(json.dumps(settings, sort_keys=True).encode()).hexdigest()


def require_local_engine():
    context = os.environ.get("DOCKER_CONTEXT")
    endpoint = os.environ.get("DOCKER_HOST") if not context else None
    if not endpoint:
        args = ["docker", "context", "inspect"] + ([context] if context else [])
        endpoint = json.loads(run(args + ["--format", "{{json .Endpoints.docker.Host}}"])).strip()
    require(endpoint.startswith("unix://"), "local_linux_docker_socket_required")


def compare_baseline(before, report, ids, image_id, phase):
    require(before["status"] == "PASS" and before["mode"] == "accept" and
            before["phase"] == "baseline" and before["settingsSha256"] == report["settingsSha256"] and
            before["runtimeImageId"] == image_id, "baseline_settings_mismatch")
    require(all((ids[name] == before["containers"][name]) == (phase == "after-restart")
                for name in ids), "unexpected_container_identity")
    require(all(report["startedAt"][name] != before["startedAt"][name] for name in ids),
            "containers_have_not_been_restarted")


def preflight(resolved, settings, report):
    require(platform.system() == "Linux" and platform.machine() in ("x86_64", "amd64"), "linux_amd64_required")
    require_local_engine()
    report["dockerServerVersion"] = run(["docker", "version", "--format", "{{.Server.Version}}"] ).strip()
    report["composeVersion"] = run(["docker", "compose", "version", "--short"]).strip()
    report["containerToolkit"] = run(["nvidia-container-cli", "--version"]).strip()
    report["gpus"] = gpu_memory()
    inventory = {row["uuid"]: row for row in report["gpus"]}
    require(all(uuid in inventory for uuid in settings["gpuUuids"]), "selected_gpu_missing")
    report["targetHardware"] = all("RTX 3090" in inventory[uuid]["name"] and
                                    float(inventory[uuid]["memory.total"]) >= 24000
                                    for uuid in settings["gpuUuids"])
    processes = run(["nvidia-smi", "--query-compute-apps=gpu_uuid,process_name,used_gpu_memory",
                     "--format=csv,noheader,nounits"], 10)
    report["computeProcesses"] = [{"gpuUuid": row[0].strip(), "name": Path(row[1].strip()).name,
                                   "usedMiB": row[2].strip()} for row in csv.reader(io.StringIO(processes)) if row]
    require(not any(row["gpuUuid"] in settings["gpuUuids"] for row in report["computeProcesses"]),
            "selected_gpu_is_busy_stop_conflicting_services")
    require(not any("ollama" in name.lower() for name in run(["ps", "-eo", "comm="]).splitlines()),
            "ollama_is_running_resolve_before_launch")
    report["ramKiB"] = {line.split(":")[0]: int(line.split()[1]) for line in
                        Path("/proc/meminfo").read_text().splitlines()
                        if line.startswith(("MemTotal:", "MemAvailable:"))}
    snapshot = Path(settings["snapshot"])
    report["snapshotDiskFreeBytes"] = shutil.disk_usage(snapshot).free
    verifier = runpy.run_path(str(ROOT / "scripts/verify-model-lock.py"))
    verifier["verify"](ROOT / "deploy/model.lock.json", snapshot)
    lock = json.loads((ROOT / "deploy/model.lock.json").read_text(encoding="utf-8"))
    require(settings["image"] == lock["runtime"]["repository"] + "@" + lock["runtime"]["digest"], "image_pin_mismatch")
    report["snapshotVerified"] = True
    for label, args in (("topology", ["nvidia-smi", "topo", "-m"]),
                        ("p2pRead", ["nvidia-smi", "topo", "-p2p", "r"]),
                        ("p2pWrite", ["nvidia-smi", "topo", "-p2p", "w"]),
                        ("nvlink", ["nvidia-smi", "nvlink", "-s"])):
        try:
            report[label] = run(args, 10).strip()
        except CheckError:
            report[label] = "UNAVAILABLE: inspect manually"
    # Inventory, not a proof of CUDA/MoE kernel compatibility or RAM sufficiency.
    report["requiresHardwareInference"] = True


def containers(resolved):
    project = resolved["name"]
    result = {}
    for service in ("app", "vllm"):
        ids = run(["docker", "ps", "-q", "--filter", "label=com.docker.compose.project=" + project,
                   "--filter", "label=com.docker.compose.service=" + service]).split()
        require(len(ids) == 1, "exactly_one_running_container_required")
        detail = json.loads(run(["docker", "inspect", ids[0]]))[0]
        require(detail["State"]["Running"], "container_not_running")
        result[service] = detail
    app, runtime = result["app"], result["vllm"]
    require(runtime["HostConfig"]["NetworkMode"] == "container:" + app["Id"], "stale_network_namespace")
    for detail in result.values():
        require(not detail["HostConfig"].get("PortBindings"), "unexpected_published_port")
    return result


def acceptance(resolved, settings, report, phase, baseline):
    require(platform.system() == "Linux", "linux_required")
    require_local_engine()
    details = containers(resolved)
    runtime, app = details["vllm"], details["app"]
    require(runtime["Config"]["Image"] == settings["image"], "running_image_pin_mismatch")
    require(runtime["Config"]["Entrypoint"] == resolved["services"]["vllm"]["entrypoint"],
            "running_entrypoint_mismatch")
    mounts = {mount["Destination"]: mount for mount in runtime["Mounts"]}
    for expected in resolved["services"]["vllm"]["volumes"]:
        if expected["type"] == "bind":
            actual = mounts.get(expected["target"], {})
            require(actual.get("Type") == "bind" and actual.get("RW") is False and
                    Path(actual["Source"]).resolve() == Path(expected["source"]).resolve(),
                    "running_snapshot_or_script_mount_mismatch")
    devices = runtime["HostConfig"].get("DeviceRequests") or []
    require(len(devices) == 1 and set(devices[0].get("DeviceIDs") or []) == set(settings["gpuUuids"]),
            "running_gpu_selection_mismatch")
    expected_networks = {resolved["networks"][name]["name"] for name in resolved["services"]["app"]["networks"]}
    require(set(app["NetworkSettings"]["Networks"]) == expected_networks, "running_networks_mismatch")
    actual_env = dict(value.split("=", 1) for value in runtime["Config"]["Env"])
    for key, value in resolved["services"]["vllm"]["environment"].items():
        require(actual_env.get(key) == value, "running_runtime_settings_mismatch")
    app_env = dict(value.split("=", 1) for value in app["Config"]["Env"])
    for key, value in resolved["services"]["app"]["environment"].items():
        require(app_env.get(key) == value, "running_backend_settings_mismatch")
    ids = {name: value["Id"] for name, value in details.items()}
    report["containers"] = ids
    report["startedAt"] = {name: value["State"]["StartedAt"] for name, value in details.items()}
    report["runtimeImageId"] = runtime["Image"]
    if phase != "baseline":
        require(baseline is not None, "baseline_report_required")
        before = json.loads(baseline.read_text(encoding="utf-8"))
        compare_baseline(before, report, ids, runtime["Image"], phase)
    ready = run(["docker", "exec", app["Id"], "curl", "--fail", "--silent", "--max-time", "8",
                 "http://127.0.0.1:8080/health/ready"], 10)
    require(json.loads(ready)["status"] == "Healthy", "backend_not_ready")
    report["backendReady"] = True
    samples, stop = [], threading.Event()
    def sample():
        while not stop.is_set():
            try:
                samples.append(gpu_memory())
            except CheckError:
                samples.append(None)
            stop.wait(1)
    thread = threading.Thread(target=sample, daemon=True)
    thread.start()
    try:
        deadline = int(settings["deadlineSeconds"])
        require(deadline > 0, "invalid_deadline")
        payload = (ROOT / "scripts/probe-vllm.py").read_text(encoding="utf-8")
        output = run(["docker", "exec", "-i", "--env", "INFERENCE_DEADLINE_SECONDS=" + str(deadline),
                      runtime["Id"], "python3", "-"], deadline + 15, payload)
        report["inference"] = json.loads(output)
        require(report["inference"]["status"] == "PASS", "inference_failed")
    finally:
        stop.set()
        thread.join(12)
        report["gpuSamples"] = samples
    require(samples and all(samples), "gpu_sampling_incomplete")
    report["sampledPeakUsedMiB"] = {
        uuid: max(float(row["memory.used"]) for sample in samples for row in sample if row["uuid"] == uuid)
        for uuid in settings["gpuUuids"]}
    report["phase"] = phase
    report["networkNamespace"] = "shared-with-backend"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("preflight", "accept"))
    parser.add_argument("--env-file", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--phase", choices=("baseline", "after-restart", "after-recreate"), default="baseline")
    parser.add_argument("--baseline", type=Path)
    args = parser.parse_args()
    # Reports stay outside Git and existing evidence is never overwritten.
    require(not args.output.resolve().is_relative_to(ROOT), "report_must_be_outside_checkout")
    with args.output.open("x", encoding="utf-8") as target:
        os.chmod(args.output, 0o600)
        report = {"schemaVersion": 1, "mode": args.mode, "status": "FAIL",
                  "recordedAtUtc": datetime.now(timezone.utc).isoformat()}
        try:
            resolved = config(args.env_file.resolve())
            settings = selected_settings(resolved)
            verifier = runpy.run_path(str(ROOT / "scripts/verify-model-lock.py"))
            verifier["verify"](ROOT / "deploy/model.lock.json")
            lock = json.loads((ROOT / "deploy/model.lock.json").read_text(encoding="utf-8"))
            require(settings["image"] == lock["runtime"]["repository"] + "@" + lock["runtime"]["digest"],
                    "image_pin_mismatch")
            report["model"] = {key: lock["model"][key] for key in ("repository", "revision", "license")}
            report["settings"] = settings
            report["settingsSha256"] = fingerprint(settings)
            if args.mode == "preflight":
                preflight(resolved, settings, report)
            else:
                acceptance(resolved, settings, report, args.phase, args.baseline)
            report["status"] = "PASS"
        except CheckError as error:
            report["code"] = str(error)  # Only fixed codes defined above; never provider diagnostics.
        except Exception:
            report["code"] = "server_check_failed_inspect_locally"
        target.write(json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    print(report["status"] + ": " + args.mode + "; report written (no credentials or response body)")
    return 0 if report["status"] == "PASS" else 1


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception:
        print("FAIL: cannot create report or invalid arguments", file=sys.stderr)
        sys.exit(1)
