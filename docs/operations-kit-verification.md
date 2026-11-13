# DO-12 installation verification

On 2026-11-13, the local drill built and installed release
`git-860ff7d6e974460a0867145f414e55416f355a7f` on Docker Desktop's Linux
engine with Docker Compose 5.6.0 and one RTX 3060. The install and recovery
projects used separate volumes and networks and synthetic accounts and data.

| Input | Verified value |
| --- | --- |
| Kit archive used for the drill | SHA-256 `bc0ac2d954222cd8db9b25ab40478114f2a3dd11fc00949b70c0e5108a0f4858` |
| Backend image manifest | `sha256:094a5e5d3a9612a3f82d7bb55678275b6adc7564d46e39563967c6b1cf40570f` |
| Frontend image manifest | `sha256:c7d8bd22e2a0e2e745d0e3254df70dc401e502ba0ea69ca6451edee516efb093` |
| Encrypted recovery archive | SHA-256 `f10e89b447dfd4a545cea8a9cc76a24c2e87d2f9561f67368062647e4ec9d762` |

## Procedure and results

1. Ran `scripts/build-release.ps1 -Ref 860ff7d -Builder doc-reader-do10-check`
   with a fresh output directory. Verified both archive checksums and image
   IDs after import. Assembled the kit from the same revision and checked
   `kit.json` against `release.json`.
2. From the extracted kit, used `setup-local.ps1 -SkipDatabaseStart`, a
   disposable localhost TLS certificate, and the isolated Compose override
   described in the [operations guide](operations-kit.md). The first attempt
   stopped at a relative credential path. The rerun used the absolute path
   now documented in the guide. Set `OLLAMA_WORKERS=1`,
   `OLLAMA_NUM_PARALLEL=1`, `OLLAMA_THINK=false`,
   `INFERENCE_MAX_OUTPUT_TOKENS=128`, and `API_FIXTURES_ENABLED=false`.
   Copied the approved cached Ollama models read-only into each project's
   separate model volume before startup.
3. Started the install project with `docker compose ... up --detach --no-build
   --wait`. Nginx served the frontend over loopback HTTPS and all backend
   readiness probes passed. The 22 applied migration IDs matched the kit.
   The drill signed in, saved a two-message chat and non-default settings,
   registered one synthetic document, verified its download SHA-256 and
   denial for an unassigned account, and obtained a grounded query response
   after indexing.
4. Stopped the frontend and app, streamed `pg_dump` through `age`, and verified
   the encrypted archive with authenticated decryption and `pg_restore`.
   Brought down the install project while preserving its data volumes. Started
   only PostgreSQL in a second project, restored to the empty database, and
   verified the same 22 migration IDs before starting the recovered app.
5. The recovered stack served HTTPS and passed Compose health checks. The
   existing accounts signed in again and the saved chat and settings matched
   the install baseline. The restored document downloaded with SHA-256
   `885f641ac79721b14ac343967a413014b50ac7550fbba17fcb0455b676f43b11`
   and the unassigned account still received HTTP 404. Refresh populated the
   fresh Qdrant collection and the grounded query succeeded. The drill
   containers, networks, and volumes were removed afterward.

The handoff kit adds this protocol and the explicit cache, TLS, and restore
commands to the guide. Its deployment inputs were compared byte for byte
with the kit used for the drill.

## Secret and license checks

The kit scan matched no local credential values, encoded representations,
supported private-key or token patterns, or private credential paths. The
same known-value and token-pattern checks passed for both loaded Docker image
configurations. This was a scoped scan of the kit and image configuration.

The pinned server model and embedding metadata verifiers passed. The cached
Ollama license blobs used by the local drill matched the manifest digests
and contained Apache-2.0 license text.

| Local model | Verified license blob |
| --- | --- |
| `qwen3.5:4b` | `sha256:50cbab8a892c5f2993b8c7351a99182507472def3b1374558308605d99b86b32` |
| `nomic-embed-text:latest` | `sha256:c71d239df91726fc519c6eb72d318ec65820627232b2f796219e87dcf35d0ab4` |

## Remaining acceptance work

- Compare the kit against section 16 of `ТЗ ИИ11.docx` when the specification
  is available.
- Record the project owner's distribution terms and complete the image
  dependency, notices, and CUDA redistribution review before operational
  handoff. The frontend build reported one high-severity npm advisory for
  `follow-redirects` 1.16.1. Release owners still need to triage its impact on
  the shipped bundle.
- The local drill used a self-signed certificate, a loopback-only operator API,
  cached models, and synthetic data. Public DNS and ACME, NAS restoration,
  the Linux backup timer, and the dual-RTX-3090 vLLM/TEI profile still require
  their deployment checks.
