# HTTPS ingress and network boundaries

Nginx is the application entry point. The base stack defaults to HTTP/HTTPS on
loopback ports 3000/3443; `FRONTEND_BIND_ADDRESS` selects a LAN bind address.
The public overlay publishes only ports 80 and 443.
HTTP application requests receive a 308 redirect to the configured canonical
HTTPS host. The sole HTTP exception serves ACME domain-validation tokens.
No certificate or key is embedded in either image.

`geo-summary.ru` is the proposed domain, not an asserted owned/provisioned
deployment. The hostname is configuration, so it can change without source edits.
The repository has no target server, DNS credentials, BE-02 document or approved
VPN/gateway configuration. Public access was selected for this card. The public
configuration uses direct Nginx ingress; it does not invent a VPN or a gateway.

## First public deployment

A public certificate tells the browser that a trusted certificate authority has
verified control of the hostname and signed its public key. The matching private
key remains on the server. Certbot obtains and renews the certificate using the
ACME protocol. The supplied workflow uses Let's Encrypt HTTP-01 validation.

Before issuance, the deployment owner must:

1. Confirm ownership/control of the chosen domain and the host receiving traffic.
2. Point its DNS A record to that host's public IPv4 address. Publish an AAAA
   record only when IPv6 is actually routed to the same ingress; this overlay
   publishes IPv4. Remove stale records or configure the IPv6 gateway deliberately.
3. Route public TCP 80 and 443 through any NAT/firewall to this host. Port 80
   must remain reachable for HTTP-01 renewals. Permit no public backend/database/
   vector/inference ports. Restrict SSH/RDP/Docker administration separately to
   the approved management network. Do not expose the Docker API.
4. Choose the certificate contact email and review the current
   [Let's Encrypt subscriber agreement](https://letsencrypt.org/repository/).
   Running issuance with `-AcceptTerms` is the operator's explicit authorization.

Use Docker Compose supporting `!override` (2.24.4+) and the repository's existing
GPU/health-wait options. Public hosting must support the application's existing
GPU requirements or provide its separately approved CPU/inference configuration.

From the repository root:

```powershell
Copy-Item deploy/public.env.example deploy/.env
# Edit deploy/.env locally: fill PUBLIC_HOST and ACME_EMAIL.
./setup-local.ps1 -SkipDatabaseStart -Public
./scripts/manage-certificate.ps1 -Action Issue -AcceptTerms
./start.ps1 -Public -OpenBrowser
./scripts/manage-certificate.ps1 -Action Check
```

The issuance script uses the email in `deploy/.env`, or an explicit `-Email`.
It starts only a temporary Certbot standalone listener on port 80, before Nginx
has a certificate. Stop any existing frontend/other listener on that port first;
the script never stops a running service automatically. For an initial rehearsal
add `-Staging`; staging material is saved under a separate `staging/` directory,
never the production lineage. Staging certificates are not browser-trusted.
Run production issuance before application startup.

Certbot and Nginx share a protected host certificate directory. The expected
lineage is `TLS_DIRECTORY/live/PUBLIC_HOST/{fullchain.pem,privkey.pem}`. Certbot
manages its `archive/`, `live/` symlinks, and account state. Keep that complete
directory private and backed up; do not copy only symlinks. `TLS_DIRECTORY` must
stay under ignored `.secrets/` or outside the repository, including ACME account
keys as well as certificate files. The deployment scripts enforce this boundary.
Windows hosts must
support Docker Desktop file sharing and the symlinks used by Certbot; a Linux
deployment host is also supported with PowerShell 7 and Docker. If using an
existing certificate authority, provision the full chain and matching private
key in this same layout, with the server hostname in the SAN extension.

Use `./start.ps1 -Public` consistently. Raw public Compose operations need both
environment files and the public overlay:

```powershell
docker compose --env-file .env --env-file deploy/.env -f compose.yaml -f deploy/compose.public.yaml ps
```

By default, the base configuration binds HTTPS to loopback and requires a
locally trusted certificate covering `localhost` in the same lineage layout.
It does not silently generate an untrusted certificate or modify OS trust stores.
`start.cmd` selects this local mode. Use PowerShell with `-Public` for public hosting.

### Local Windows setup

From the repository root, using PowerShell 7.4 or newer:

```powershell
pwsh -NoProfile -File scripts/setup-local-https.ps1 -Trust
docker compose up -d --build --no-deps --wait frontend
```

The helper creates a one-year self-signed localhost development certificate and
matching key under the configured private TLS directory. `-Trust` explicitly adds
only that public leaf certificate to the Windows current user's trusted root
store; it does not install a signing CA or change machine-wide trust. Windows may
ask for confirmation. Without `-Trust`, it only prepares the files. Existing valid
files are reused; incomplete, mismatched or expiring files require explicit repair
or renewal and are not overwritten. This helper rejects LAN/public hostnames.

Open **https://localhost:3443/** (or the configured HTTPS port). HTTP on port 3000
redirects to the canonical HTTPS URL, including entry through `127.0.0.1:3000`;
use `localhost` for the final HTTPS URL.
An anonymous `/backend/api/auth/me` over HTTPS must return `401` with
`authentication_required`, allowing the frontend to show login. HTTP sent directly
to protected backend routes is deliberately rejected with `403`; do not disable
`AUTH_REQUIRE_HTTPS` to work around an outdated frontend image. If port 3443 is
absent from `docker compose ps`, recreate the frontend using the command above.
This recreates only frontend; rebuild backend separately when its code changes.

For subsequent full local starts on a host without NVIDIA Docker support, use
`./start.ps1 -Cpu -OpenBrowser`. Keep `-Cpu` for that host; the base Compose file
requests GPU access. The optional `deploy/compose.debug.yaml` overlay publishes
backend port 5080 for local tools; browser traffic still uses HTTPS through Nginx.

If HTTPS works but auth still returns `403`, compare the actual
`doc-reader_frontend` Docker subnet with `TRUSTED_PROXY_NETWORKS` and the Compose
`PROXY_SUBNET`. An old network can survive an image rebuild. They must agree;
recreate the dedicated proxy network with app/frontend stopped when migrating an
older setup, preserving persistent volumes and PostgreSQL. Do not trust arbitrary
forwarded headers or disable HTTPS to hide a network mismatch.

To remove local trust later, remove this certificate by its thumbprint from
`Cert:\CurrentUser\Root` using the Windows certificate manager. Never commit the
private TLS directory or use this development certificate for public deployment.

Verified locally on 2026-11-01: certificate creation and repeat reuse succeeded;
frontend image built and Nginx configuration passed `nginx -t`. The legacy proxy
network was replaced with configured `172.29.244.0/24`; app/frontend are healthy,
PostgreSQL was not restarted. Curl verified TLS without `-k`: HTTP IP entry gives
308 to `https://localhost:3443/`, HTTPS page gives 200, anonymous auth/me gives
401 `authentication_required`, and readiness reports healthy PostgreSQL/Ollama/
Qdrant. A real Chromium check with TLS verification enabled followed the redirect
to `/login`, observed auth/me 401 and found the visible password input. No login
credentials or model prompts were submitted. Backend reused its existing image;
this check does not verify merged backend code or model inference.

## Local network access

To share the app with several people on a LAN, set these values in the root
`.env`, using a hostname that resolves to this server on each client:

```dotenv
FRONTEND_BIND_ADDRESS=0.0.0.0
PUBLIC_HOST=doc-reader.lan
FRONTEND_HTTPS_PORT=3443
OLLAMA_NUM_PARALLEL=4
OLLAMA_WORKERS=
OLLAMA_MAX_QUEUE=64
```

`doc-reader.lan` is an example; use your actual LAN DNS name. You can bind to the
server's specific LAN IP instead of all interfaces. Install a certificate and
key covering that hostname at
`TLS_DIRECTORY/live/PUBLIC_HOST/{fullchain.pem,privkey.pem}` and ensure the
clients trust its issuing authority. The existing `localhost` certificate does
not cover another hostname. Allow the HTTPS port through the server's firewall
for the intended LAN clients, rerun `start.cmd`, then open
`https://doc-reader.lan:3443` from those clients. Each person signs in with their
own account; an administrator can create accounts in the web app.

This uses the existing authenticated HTTPS ingress. Database, Ollama and Qdrant
ports stay private. Application setup does not change firewall rules, DNS or OS
certificate trust. Requests within one chat remain ordered, while separate
chats use separate inference workers or the configured parallel model slots.
Managed Qwen3.5 defaults to two workers because its bundled runner cannot use
parallel slots. Each worker loads a model copy; more workers/slots require more
memory and share token-generation throughput. Set `OLLAMA_WORKERS=1` for serial
generation on a memory-constrained host.

## Network and endpoint contract

| Boundary | Members / access |
| --- | --- |
| Edge | Nginx and temporary Certbot; only Nginx 80/443 published during normal operation |
| Private proxy | Nginx and backend; internal bridge; configurable `PROXY_SUBNET` |
| Database | Backend and PostgreSQL; internal bridge; no published database port |
| Outbound egress | Backend only; allows model downloads; not shared with Nginx |
| Inference/vector services | Existing processes bound to backend loopback on 11434, 6333 and 6334; no host ports |

The trusted proxy subnet defaults to `172.29.244.0/24`; choose a non-overlapping
subnet for the deployment if needed. ASP.NET trusts one hop of forwarded source
and scheme only from this subnet. Nginx replaces client-supplied forwarding
headers. Session cookies are Secure; the proxy also enforces Secure/HttpOnly/
SameSite flags. Public HTTPS sends HSTS with a one-year lifetime, without
automatically applying it to other subdomains. Unknown hostnames are rejected.

Only `/backend/api/auth`, `/backend/api/chats`, `/backend/api/users` and
`/backend/query` (including their current subordinate routes) reach the backend.
Authentication/roles remain the API's responsibility. Backend root readiness,
metrics, diagnostics, Swagger/OpenAPI, Ollama APIs, and unknown backend routes
are not exposed. Nginx health runs on container loopback port 8081, never a
published interface. Backend readiness is checked inside its container.

An external L4 gateway may pass ports 80/443 to Nginx without terminating TLS.
If the deployment instead introduces an L7 TLS-terminating gateway, document its
hostname, certificate owner, source addresses, upstream TLS validation and limits
before changing the trust configuration. Do not trust arbitrary forwarded
headers or open backend ports as a shortcut. A VPN is not required for the
selected public user access; management VPN/gateway approval remains an operator
responsibility.

When upgrading the old non-internal proxy network, stop the old stack with
`docker compose down` (without `-v`) before setup. Setup replaces only an unused
legacy proxy network; it refuses to remove one with attached containers. Existing
data volumes are preserved. Visual Studio debugging publishes backend HTTP only
on host loopback port 5080 and is a development/maintenance path, not public ingress.
Development Vite/Visual Studio configurations must not be deployed as public access.

## Request and chat limits

The current client renders streamed answer fragments and does not automatically
retry message submission. The previous proxy allowed 600 seconds; this remains the
baseline until BE-02 supplies different requirements.

| Setting | Default | Meaning |
| --- | --- | --- |
| `MAX_REQUEST_BODY` | `16m` | Entire HTTP body; larger requests return 413 before forwarding |
| `CHAT_PROXY_READ_TIMEOUT` | `600s` | Maximum idle interval waiting for upstream response bytes |
| `CHAT_PROXY_SEND_TIMEOUT` | `600s` | Maximum idle interval sending to upstream / downstream client |
| Connect timeout | `10s` | Establishing the backend connection |
| Client body timeout | `60s` | Idle interval between client upload reads |

These are idle timeouts, not an overall generation deadline. Buffering/caching
of API responses and proxy retries are disabled, preventing replay of chat POSTs
and supporting concurrent streamed replies. The body cap is below the
existing Kestrel default; it does not change application validation or model
context limits. Any public gateway/load balancer must permit at least the same
body size and idle response period; otherwise it becomes the effective limit.
See [Nginx proxy timeout semantics](https://nginx.org/en/docs/http/ngx_http_proxy_module.html#proxy_read_timeout).

## Renewal, replacement and domain changes

On the deployment host run:

```powershell
./scripts/manage-certificate.ps1 -Action Renew -DryRun
./scripts/manage-certificate.ps1 -Action Renew
./scripts/manage-certificate.ps1 -Action Check
```

Renewal writes HTTP-01 tokens into the shared webroot while Nginx continues
serving HTTPS. A successful Certbot run is followed by `nginx -t`, graceful
reload and a fresh system-trusted hostname check. Failure before reload leaves
the existing workers serving their loaded certificate. Mounting the directory
allows renewed symlinks and atomic file replacements to become visible; mounting
individual certificate files can retain old inodes.

Use `Renew -DryRun` for the target renewal rehearsal; it performs Certbot's ACME
staging validation without replacing live certificates or reloading Nginx.

Schedule the renewal command at least twice daily using the deployment host's
Task Scheduler/system scheduler, with a fixed working directory, a private log
and failure notifications. No scheduler is installed on this development
machine for an unprovisioned domain. Monitor actual certificate expiry and renew
well before expiration. A configured periodic command alone is not evidence
that renewal works; rehearse against ACME staging and retain deployment evidence.

For a frontend-only rebuild of the public deployment, use
`./rebuild-frontend.ps1 -Public` (or `rebuild-frontend.cmd -Public`). Keep the
public flag/environment files on subsequent operations so an update does not
replace the public ingress with local defaults.

For manually managed certificates, stage the renewed chain/key in protected
storage, validate hostname/expiry and matching key, atomically update the lineage,
run `nginx -t`, then reload and verify the new fingerprint from a fresh client.
Retain the previous matching pair for rollback. On failure restore that pair and
reload; never copy private key material into terminal/build logs.

To change the domain, retain the old DNS while preparing the new domain/DNS,
update `PUBLIC_HOST`, obtain a new certificate, then recreate Nginx and verify
the new hostname from an external browser. Standalone issuance requires a
scheduled frontend stop on port 80. Update bookmarks/gateway/DNS and remove the
old domain only after validation; HSTS clients still require HTTPS on the old
domain during a redirect transition. Revoke a compromised key/certificate using
the issuing authority's procedure and rotate the private key.

## Acceptance and remaining external checks

`pwsh -File ./scripts/verify-https-deployment.ps1` builds no images; run
`docker compose build` first. It creates a uniquely scoped deployment using the
real images/configuration, a disposable database, a private test CA and an
Ollama transport fixture. It verifies TLS chain/hostname without `-k`, redirects,
secure cookies, service endpoint restrictions, large bodies, a 65-second reply,
certificate replacement/reload and peer-network isolation. It does not install
the test CA into any OS/browser trust store. Its resources and temporary keys
are removed; private logs remain under ignored `.tools/`.

The current chat-message API has an existing ASP.NET record validation metadata
error for `SendChatMessageRequest.ContextTokens` and returns HTTP 500 before
inference. This card does not modify that API/business contract. Large/long
inference transport is verified through `/backend/query` using the same proxy
limits; full chat-message acceptance must be repeated after that API card fixes
the validation error.

Public acceptance additionally requires a real server and DNS, production ACME
issuance, a browser on the target network showing no certificate error, an
external port scan, and an actual renewal rehearsal. Those cannot be claimed
for the suggested domain before its ownership/hosting/DNS are provisioned.
See [Certbot webroot documentation](https://eff-certbot.readthedocs.io/en/stable/using.html#webroot).
