# Deployment diagnostics

Run from the repository root with PowerShell 7 and access to the deployment's
Docker context. Pass the deployment's overlay files and environment file when
applicable. Omit those arguments for the base deployment.

```powershell
pwsh -NoProfile -File scripts/collect-diagnostics.ps1
pwsh -NoProfile -File scripts/collect-diagnostics.ps1 -RequestId <response-request-id> -LogTail 400
```

The JSON report contains container state, health, restart counts, exit codes,
OOM flags, counts of lines resembling warnings or errors, readiness results,
indexing queue counts and GPU usage and VRAM in MiB. A requested ID is used
locally to match retained logs and produce counts and fixed categories.
The report omits raw lines, headers, request IDs, environment values, SQL rows,
prompts, conversation content and document paths by selecting fields at
collection time. Keep raw logs and credentials in the operator's environment.
Use `scripts/verify-diagnostic-collector.ps1` to exercise the report with
synthetic confidential inputs.

Inference overload and queue timeout counts cover persisted message requests.
They are cumulative for the rows still in the database. They do not measure
live inference queue depth or cover requests without a persisted outcome.
An unavailable probe means that the measurement could not be collected.
GPU data is normally unavailable in CPU-only deployments.

| Symptom | Operator check |
| --- | --- |
| Model requests fail or stall | Compare readiness for `ollama`, its workers, or `inference` with the overload and queue timeout counters. In a local Ollama deployment, use `docker compose exec -T app ollama ps` to check loaded models and CPU/GPU placement. Compare VRAM usage with the configured model and context size. |
| Database unavailable | Check `postgres` readiness, container health and restart count. Review Docker storage space and confirm the app and PostgreSQL share the expected network. Inspect credential configuration locally and use readiness to verify the result. |
| Qdrant unavailable | Check `qdrant` readiness. For the bundled deployment, inspect the app container state and check space on the Qdrant storage volume. For a separate Qdrant instance, check reachability and storage on that host. |
| Disk fills | Run `df -Pk` on the Linux Docker host for the Docker data filesystem and check free space on the PostgreSQL, Qdrant and model volumes. Inspect the container's effective logging policy with `docker inspect --format '{{json .HostConfig.LogConfig}}' <container>`. |
| NAS documents stop working | Check the host CIFS mount and the app's NAS probe before rebuilding the index. Follow the [NAS outage and recovery procedure](nas.md#diagnose-and-recover). |

For fault drills, use a disposable deployment with synthetic data. Capture
the baseline report, inject one dependency failure at a time, and compare
readiness before and after recovery. Save the failed HTTP response's
`X-Request-ID` locally and run the collector with that value. A zero match
can occur when a request never reached the API, the ID was never emitted in
a retained log line, or the line rotated out. For readiness failures, the
response also carries the dependency status and request ID together.

See the [DO-11 load pilot](load-pilot.md) for concurrent traffic and indexing
profiles and the local RTX 3060 results.
