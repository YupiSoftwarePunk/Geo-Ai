# Backend and deployment merge reconciliation

Source remote: `geo-api` (`API-Transit/Geo-AI`). Audited on 2026-10-27.

- `RiftSquadronLatest`: `f43cb42695c8f05ef829829c2dabfafc2dd56764`
- `backend-dev`: `63cb5cf320c78236fc1dc6ad46dad47f05ecb664`
- Shared development base before the earlier merge: `f325186`.
- Earlier merge: `fbe9bf0`, whose backend parent is `1441d80`.

The earlier merge already made RiftSquadronLatest an ancestor of backend-dev.
A normal merge therefore reproduces its resolutions. This new merge retains both
histories and reconciles the affected behavior rather than choosing one tree.

## Reconciled overlaps

| Area | Result |
| --- | --- |
| Local setup | Restored `_FILE` paths, bootstrap password validation, migration of legacy credential assignments out of `.env`, HTTPS settings and trusted proxy settings. Retained every new model, vector, RAG, history and pagination setting. Setup remains idempotent. |
| Runtime and EF tools | Moved secret loading to Infrastructure and use it from runtime and the single Infrastructure EF factory. Removed the obsolete API factory. Retained dotenv support, command-line configuration and connection-string validation. Configured secret files override direct values; blank optional paths are ignored. |
| Configuration failures | Secret-file errors use the backend's sanitized configuration error handling and stop before database access. File contents, private paths and parser inner exceptions are omitted. |
| HTTPS proxy and HTTP pipeline | Trusted forwarded headers are registered through `AddBackend` and applied first in `UseBackend`, before authentication, CSRF and rate limiting. Retained request IDs, structured errors, anonymous health routes and API validation. |
| Build and deployment secrets | Restored the `.env*`, `.secrets`, certificate and key exclusions lost from the web project. Docker build-context exclusions and secret mounts remain intact. |
| GPU and CPU operation | Restored NVIDIA runtime settings and default GPU access. `start.ps1 -Cpu` and `setup-local.ps1 -Cpu` select a CPU overlay with zero GPU layers. The same option works with `-Public`. |
| Backend debug access | Backend ports remain private by default, including public deployments. `deploy/compose.debug.yaml` preserves backend-dev's optional loopback port 5080 for local tools. Browser sessions use Nginx HTTPS. |
| Documentation | Removed committed merge-conflict markers. Kept enforced HTTPS and the backend's configurable context length without an artificial 4096 cap. Updated backend startup instructions for debug and CPU overlays. |

The backend-dev four-layer architecture, account/session management, API routes,
DTOs, validation, structured error contract, pagination, model/storage options,
health checks, request diagnostics, OpenAPI, planned contract, HTTP fixtures,
frontend adaptations and CI workflow are retained. Database migrations and their
model snapshot remain in Infrastructure; the architecture test verifies that
moving them does not change the database model.

RiftSquadronLatest's TLS ingress, certificate lifecycle scripts, private proxy
and database networks, persistent volumes, secret delivery and maintenance
scripts, optional NAS/backend TLS overlays, frontend Nginx configuration, and
HTTPS development proxy remain present.

## Validation

| Requirement | Evidence |
| --- | --- |
| All three mounted secret types override direct values without stripping intentional spaces | `SecretConfigurationTests.MountedSecretOverridesDirectValueAndOnlyTrimsLineEndings` |
| Optional empty file paths preserve direct configuration | `SecretConfigurationTests.UnconfiguredFilePreservesDirectConfiguration` |
| Invalid files fail safely and do not silently fall back | `SecretConfigurationTests.InvalidSecretFailsWithSanitizedConfigurationError` |
| EF tooling combines file secrets with the backend configuration contract | `ConfigurationEnvironmentTests.DesignTimeCombinesSecretFileWithValidatedBackendConfiguration`, `DesignTimeValidatesConnectionStringLoadedFromSecretFile` |
| Runtime rejects unreadable files before migrations without exposing private paths | `StartupConfigurationTests.MissingSecretFileStopsBeforeMigrationsWithoutExposingPath` |
| HTTPS/client IP trust, header symmetry, Secure session cookie, request IDs and structured errors work together | `ProxyDeploymentTests.ProxyTrustControlsHttpsAndClientIpWithoutLosingErrorContract` |
| Invalid proxy settings are sanitized | `ProxyDeploymentTests.InvalidProxyConfigurationIsSanitized` |
| Setup preserves credentials and all settings on repeated runs; bootstrap length boundaries remain enforced | `scripts/verify-merge-setup.ps1`, including `Assert-SetupContract`; disposable configuration and mocked Docker only |
| Existing backend behavior and contracts | Full suite: **236 passed, 0 failed, 0 skipped**; TRX parsed and all cases accounted for |
| Frontend compatibility | `npm.cmd run build` and `npm.cmd run lint` passed |
| Repository analyzer checks | `dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn` passed |
| Release output | Release publish succeeded; output contains all four backend assemblies and no dotenv, secret-directory or private key/certificate files |
| Deployment modes | Resolved default, CPU and debug Compose configurations validated; secret-file mounts, enforced HTTPS and internal networks retained; GPU/CPU and loopback port assertions passed |

Backend suite command:

```powershell
dotnet test doc-reader.Tests/doc-reader.Tests.csproj --configuration Release --no-restore --logger "trx;LogFileName=merge-full.trx"
```

No Docker engine was available during this audit. The real PostgreSQL rotation,
TLS/certificate lifecycle, container startup, GPU inference and NAS integration
checks were not rerun. Existing verification scripts and historical acceptance
reports remain available; those historical results are not new merge validation.
No application database, actual credentials or existing container storage was
modified during validation.
