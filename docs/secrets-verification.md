# Secret delivery verification

Verified locally on 25 October 2026 against the current PostgreSQL/Ollama/Qdrant
deployment baseline.

| Check | Result |
| --- | --- |
| Backend build and both Docker image builds | Passed; backend has two existing Qdrant deprecation warnings |
| Legacy local credential migration | Passed; password assignments removed from `.env`, values retained in protected secret files |
| Windows PowerShell 5.1 and PowerShell 7 setup | Passed with `-SkipDatabaseStart`; current-user and SYSTEM ACLs checked |
| Empty-template deployment | Passed with `scripts/verify-secret-deployment.ps1`; backend migrated and bootstrapped a disposable database |
| Password enforcement and rotation | Wrong password rejected before rotation; new password accepted after replacement/recreation; old password rejected; backend ready |
| Source-independent rotation | Only disposable database role and mounted files changed; no rebuild or source changes required |
| Missing/empty backend secret | Startup rejected with sanitized messages |
| Frontend build guards | Extra `VITE_*` setting and credential-bearing API URL rejected |
| Known-secret scans | No supplied local values detected in eligible Git files, reachable textual history, supplied build logs, image history, or frontend assets copied from the built image |
| Disposable deployment scan | Both random database passwords and bootstrap password absent from captured runtime logs and container metadata |
| Backend image file check | No `.env`, `.env.container`, PFX or key files found in application output |
| Deployment overlays | Combined base/TLS/NAS Compose configuration validated with placeholder paths |
| Cleanup | Disposable containers and database volume removed; existing application database storage untouched |

The database probe initially exposed loopback trust authentication. Production
health/setup probes now connect to `postgres` rather than loopback to exercise
network password authentication.

NAS connectivity and real certificate renewal/revocation require deployment
infrastructure and were not exercised. Current inference uses backend loopback
without tokens; remote provider authentication remains an integration dependency.
Full GPU/model inference was excluded from the disposable configuration check.
Known-secret and selected-pattern scans do not establish the absence of unknown
credentials or inspect remote CI logs. See [the runbook](secrets.md) for release
checks and rotation procedures.
