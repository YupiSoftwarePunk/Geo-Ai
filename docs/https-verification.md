# HTTPS verification evidence

Verified on 25 October 2026 with the built Docker images and an isolated
deployment cloned from the real Compose configuration. No public DNS, public
listener, production certificate request or OS/browser trust change was made.
The suggested domain remains `geo-summary.ru`; no hosting/ownership is assumed.

| Checklist item | Implementation and evidence | Remaining target acceptance |
| --- | --- | --- |
| Reverse proxy, certificates and HTTP redirect | Nginx TLS 1.2/1.3; configurable hostname; 308 canonical redirect; pinned Certbot issuance/renewal scripts; read-only certificate directory; ACME webroot tested | Actual public DNS, domain-control validation and production certificate issuance |
| Private PostgreSQL/Qdrant/inference and service endpoints | Backend host port removed; separate edge/proxy/database/egress networks; proxy allowlist; loopback-only health listener; service routes returned 404; fresh edge peer could not connect to internal IP/ports; frontend could not reach database/inference fixture | External scan of the actual hosting/gateway; full GPU services were not started in the fixture |
| Chat proxy limits and remote access | Public-domain ingress selected; only Nginx 80/443 in resolved public configuration; 600-second proxy idle limits, 16 MiB request limit and retries disabled | Apply matching limits/firewall rules to the actual server or any gateway; no VPN was selected/provisioned |
| Browser HTTPS without a certificate error | Disposable CA chain, expiry and hostname validated with curl and SslStream; HTTPS login and Secure session cookie passed; forwarding spoof headers did not change backend HTTPS scheme | Browser on target public domain/network, using a real trusted production chain |
| External services unreachable | Published-port metadata and direct-IP probes from a separate edge-network container passed; base/public Compose configurations validated | Real external host/network scan |
| Certificate replacement, large request, long response | Changed certificate/key, validated Nginx config, gracefully reloaded, checked new served fingerprint and trusted chain; 2 MiB authenticated request succeeded; 17 MiB body received 413; 65-second response succeeded | Real ACME renewal rehearsal and chat-message API recheck described below |

Commands used:

```powershell
dotnet build doc-reader/doc-reader.csproj --no-restore
docker compose build
pwsh -File ./scripts/verify-https-deployment.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File ./setup-local.ps1 -SkipDatabaseStart
./scripts/check-secret-exposure.ps1 -IncludeHistory -RequireFrontend -BuildLog .tools/secret-validation/https-image-build.log,.tools/secret-validation/https-backend-build.log
```

Backend and image builds passed, with two pre-existing Qdrant deprecation
warnings. Windows PowerShell setup and script syntax checks passed. Supplied
secret values were absent from checked Git/history/build logs and disposable
runtime logs. Disposable containers, networks, database storage and private test
keys were removed; private logs remain under ignored `.tools/`.

The test CA has no revocation service. Only the disposable check permits
best-effort missing-CRL handling on Windows, while still validating certificate
chain, validity and hostname. Production `manage-certificate.ps1 -Action Check`
uses normal system trust and revocation behavior, with no `-k` or certificate
validation bypass.

## Existing API blocker

The real `/api/chats/{id}/messages` endpoint failed before inference with HTTP 500:
ASP.NET reports validation metadata on the `ContextTokens` property of positional
record `SendChatMessageRequest`, where it expects constructor-parameter metadata.
That contract/API issue predates this environment card and was left unchanged.

Large-body and delayed-response transport was therefore verified using the real
authenticated `/backend/query` endpoint and a disposable Ollama transport
fixture, through the same Nginx limits. This verifies the environment behavior;
it is not a claim that full chat-message business flow currently passes.
Recheck the chat endpoint after its API card corrects validation metadata.

See [the deployment and renewal runbook](https.md) for the external steps needed
before marking public deployment acceptance complete.
