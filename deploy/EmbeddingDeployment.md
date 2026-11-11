# DO-03: embedding runtime and reranker resources

Recorded: 2026-11-08. Subtasks 1–2: model pin and isolated runtime profile.
The profile and synthetic checks are implemented. No real embedding model has
been loaded; target-host deployment and measurements remain pending review.

## Existing implementation and integration boundary

- The current Ollama prototype already provides embeddings. Defaults are
  `nomic-embed-text`, 768 dimensions, batches of 24, GPU layers 999 and an infinite
  transport timeout. These defaults were implemented before DO-03; they do not
  pin an embedding artifact or isolate its memory from generation.
- [RagPipeline](../doc-reader.Infrastructure/AI/RagPipeline.cs) supports Ollama
  and an independently configured OpenAI-compatible embedding endpoint. Select
  `EMBEDDING_PROVIDER=openai`, `EMBEDDING_BASE_URL=http://embedding:8080/v1/`,
  `EMBEDDING_MODEL=geo-ai-embedding`, `EMBEDDING_DIMENSIONS=1024` and a new
  compatible collection; set `EMBEDDING_API_KEY_FILE` to the mounted secret.
  Gateway batches are limited to four. Target-host execution is still required.
- DO-02 proposes Qwen3-Embedding-0.6B as a multilingual CPU pilot. Its main model
  profile reserves two GPUs for generation; this step preserves that allocation.
- The specification `ТЗ ИИ11.docx` v1.0 is absent from this checkout. This plan
  follows the supplied DO-03 card and existing configuration/contracts. Compliance
  with the unavailable sections 2, 6 and 12 remains to be checked.
- BE-02 public HTTP DTOs and frontend remain unchanged. A new collection and
  full reindex are required before switching embedding models in production.

## Pinned embedding candidate

[embedding-model.lock.json](embedding-model.lock.json) records all 12 upstream
file entries with sizes and Git blob SHA-1 or LFS SHA-256. The separate
[Compose override](compose.embedding.yaml) implements the runtime profile.
[verify-embedding-model.py](../scripts/verify-embedding-model.py) checks the lock
and optionally every snapshot hash plus model/pooling/license semantics.
[prepare-embedding-model.py](../scripts/prepare-embedding-model.py) reuses the
DO-02 resumable downloader with that embedding-specific verifier. The DO-02
entry points and their FP8 checks remain unchanged.

| Field | Pinned value |
|---|---|
| Repository | `Qwen/Qwen3-Embedding-0.6B` |
| Revision | `97b0c614be4d77ee51c0cef4e5f07c00f9eb65b3` |
| License | Apache-2.0, declared in the pinned model card |
| Architecture | `Qwen3ForCausalLM` |
| Output | 1024 floats, last-token pooling, L2 normalization |
| Weights | Unquantized BF16 artifact, 1,191,586,416 bytes |
| Model position limit | 32,768; this is not the proposed service input limit |
| Runtime candidate | TEI v1.9.4, Linux amd64 CPU, float32 |
| CPU image digest | `sha256:8419f533857b503ebf6ec292a95d4f1cf9c0464ac8b8abeef39518cf110e5726` |
| Gateway image | Python 3.12.12 slim-bookworm, platform digest recorded in lock |

The upstream repository has no standalone LICENSE file in its manifest. The
pinned README is the license evidence; do not claim an upstream LICENSE was
downloaded. Review redistribution notices when packaging the model.

Use all 1024 dimensions initially; request-specific dimension reduction is outside
this profile. The new index must have a separate collection (proposed
`documents-qwen3-embedding-06b-1024-v1`) and a full rebuild. Even equal dimensions
would not make vectors from different models compatible. Do not change the live
`EMBEDDING_DIMENSIONS` or reuse/delete the existing collection in this step.

The query instruction and document preprocessing must be versioned by the backend
integration task. Qwen recommends retrieval instructions for queries; documents
must not inherit a global query prefix. Use the same preprocessing and normalization
for acceptance measurements as for the intended index.

Upstream checks: model metadata, config and pooling were read; TEI release metadata
and versioned source were inspected. After the initial timeout, the CPU manifest
and image config were resolved successfully: Linux amd64, image label `cpu-1.9.4`,
source revision `e80ef225ed0e6cb1717ce632a6a84b6cf211bb67`. The Python platform
manifest was also resolved and its pinned image was used for synthetic Linux
checks. No model weights or TEI layers were downloaded; real runtime compatibility
has not been demonstrated.

## Implemented isolated runtime profile — not deployed

| Resource or boundary | Initial pilot decision |
|---|---|
| Device | CPU only; no GPU reservation or NVIDIA devices |
| Memory | TEI 8 GiB, gateway 256 MiB, verification job 256 MiB; each swap limit equals its memory limit |
| CPU | 4 CPUs, 2 tokenizer workers; measure generation interference |
| Traffic | At most 2 concurrent requests, 4 texts per client batch |
| Work budget | Gateway rejects inputs above 1024 tokens; TEI batch budget 4096 |
| Payload | At most 128 KiB of request JSON |
| Time budget | Connect 3 s, total client deadline 60 s, no automatic retries |
| Storage | Verified pinned snapshot read-only; disposable cache in a 64 MiB tmpfs |
| Startup | Offline model loading, readiness probe, `unless-stopped` restart |
| Reranker | Disabled; no image pull, process or GPU allocation |

These are configured trial ceilings, not measured capacity. The gateway also has
a 0.5 CPU limit; the offline verification job has a 1 CPU limit. FP32 weights alone require roughly
2.38 GB for about 596 million parameters; activations, attention buffers, tokenizer,
runtime, mapped files and cache require additional memory. This estimate is not an
RSS/peak bound. CPU isolation avoids embedding VRAM allocations but does not prevent
host RAM exhaustion or contention with generation. Check aggregate host headroom,
cgroup enforcement and measured peaks before admitting indexing work.

The gateway uses at most two fork workers and a Linux alarm to bound each worker's
header/body/tokenization/inference I/O to 60 seconds (idle client reads and upstream
connects have 3-second timeouts). Excess accepted connections receive 503; the
kernel socket backlog is also bounded. TEI overload becomes 503; deadline expiry
during an API call becomes 504. Provider bodies and request content are not logged.
The worker ends waiting on timeout; TEI may finish already admitted work. No retry
or guarantee of compute cancellation is implied. TEI admission/batch limits and
container memory limits remain in force independently.

For every input the gateway calls TEI `/tokenize` with special tokens enabled,
rejects counts above 1024, and only then calls `/embed` with normalization enabled
and truncation disabled. Query instructions must be included in the submitted
text, so they count toward the limit. No default query prefix is configured.
TEI's startup `--auto-truncate=true` allows its 4096 batch budget with the unchanged
32768-position model config; gateway-approved inputs stay below that ceiling and
the actual embedding request explicitly forbids truncation. Raw TEI routes are
reachable only on private loopback, not from the backend network.

Configured endpoint: `http://embedding:8080/v1/embeddings`, alias `geo-ai-embedding`.
Only app and gateway join the dedicated `internal: true` embedding network.
TEI shares the gateway namespace and binds `127.0.0.1:8081`. The DO-02 vLLM sidecar
shares app's namespace as before. No embedding ports or reverse-proxy routes are
published. Gateway allows only authenticated POST `/v1/embeddings` and GET `/health`;
there is no public health/metrics/tokenization route. Its only accepted request
fields are `model`, `input`, optional `encoding_format: "float"` and optional
`dimensions: 1024`. Input is nonempty text or an array of 1–4 nonempty texts.
The mounted `embedding_api_key` secret is independent of the generation key.
The embedding endpoint policy permits the exact `embedding` service name only
when its DNS results are private IPv4 addresses and a separate bearer key is set.
This relies on the deployment's internal network and DNS being trusted; the
generation endpoint policy remains separate.
The service must not start another Ollama process alongside DO-02.

## Server procedure — target host only

Use the existing DO-02 deployment prerequisites and external env/secrets directory.
Linux amd64 with AVX2 is required for this initial CPU profile. Confirm host RAM
headroom for the limits above in addition to generation, Qdrant, PostgreSQL and OS.
The commands below were not executed against the target model/host in this step.

```bash
# Plan first: no network access or directory creation.
python3 scripts/prepare-embedding-model.py --directory /srv/geo-ai/models
# On the server, explicitly download, resume and verify before atomic publication.
python3 scripts/prepare-embedding-model.py --directory /srv/geo-ai/models --download
python3 scripts/verify-embedding-model.py --snapshot /srv/geo-ai/models/Qwen--Qwen3-Embedding-0.6B/97b0c614be4d77ee51c0cef4e5f07c00f9eb65b3
```

Add `EMBEDDING_SNAPSHOT_DIRECTORY` from [embedding.env.example](embedding.env.example)
to the existing external `/srv/geo-ai/vllm.env`; keep the other DO-02 settings.
Before launching, grant UID/GID 65532 read access to the verified snapshot and
traverse access to every parent directory. Keep write access with the operator;
the runtime mounts it read-only. The verification container runs as that same UID
and must pass before launch. The downloader's default directory mode is 0750;
operator-owned snapshots are not automatically readable by another UID.

Create a separate key once, without printing it or overwriting an existing key:

```bash
sudo python3 - <<'PY'
import os, secrets
fd = os.open('/srv/geo-ai/secrets/embedding_api_key', os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o440)
with os.fdopen(fd, 'w') as target:
    os.fchown(target.fileno(), 0, 65532)
    os.fchmod(target.fileno(), 0o440)
    target.write(secrets.token_hex(32) + '\n')
PY
```

This assumes the existing secrets directory is already protected. The override adds
GID 65532 to app so the future adapter can read the same mounted key. Compose local
file secrets retain host permissions; relying on secret `uid`/`gid` remapping is
insufficient. Never put the real key or env file in Git or shell arguments.

```bash
dc() { docker compose --env-file /srv/geo-ai/vllm.env -f compose.yaml -f deploy/compose.vllm.yaml -f deploy/compose.embedding.yaml "$@"; }
dc config --quiet
dc pull embedding-verify embedding embedding-runtime
dc run --rm --no-deps embedding-verify
# Stop here if snapshot or permission verification fails.
dc up -d embedding embedding-runtime
dc ps embedding embedding-runtime
# Readiness includes actual TEI /health, not merely the listening gateway.
dc exec embedding python3 /opt/geo-ai/embedding-gateway.py --health
bash scripts/verify-tei-backend.sh /srv/geo-ai/vllm.env
```

The backend-network probe checks the active app configuration, independent
credential, Russian input, repeatability and 1024-dimensional normalized
vectors; it does not print credentials or vectors. It does not index documents
or prove end-to-end backend/Qdrant access. Verify indexing separately with an
isolated test document and the selected collection on the target host.

The one-shot verification service is also a startup dependency. Revalidate the
snapshot explicitly before each deployment/recreate; read-only mounts do not stop
an operator from modifying host files after verification. Neither snapshot script
overwrites a damaged published snapshot. Restarting containers assumes the same
verified immutable host snapshot. Do not replace its contents in place.

The opt-in override configures the backend embedding transport, key file, 1024
dimensions and batch size 4. Set `TEI_QDRANT_COLLECTION` to a separate empty
collection; the profile refuses to start without it. Reindex documents in that
collection before relying on retrieval. Adding the network and mounted secret
requires app recreation; follow the DO-02 sidecar procedure and coordinate the
disruptive operation. These operations were not performed locally.

Gateway and TEI likewise share a namespace. For a normal restart use
`dc restart embedding embedding-runtime`, then wait for both healthy. For recreation:

```bash
dc run --rm --no-deps embedding-verify
dc stop embedding-runtime
dc up -d --force-recreate embedding embedding-runtime
dc ps embedding embedding-runtime
dc exec embedding python3 /opt/geo-ai/embedding-gateway.py --health
```

Health is required, but it does not prove vector dimensions, retrieval quality or
coexistence. Do not publish the ports to simplify a smoke test; use a backend-network
client in the operational measurement subtask.

## Coexistence and reranker measurement gate

Run on the target host with the actual main model and agreed indexing corpus:

1. Record driver/runtime/model revisions, CPU/RAM/GPU inventory, container limits,
   collection name, dimensions, preprocessing and configuration fingerprints.
2. Baseline generation alone: Russian streaming request, TTFT, completion time,
   per-GPU VRAM, host available RAM and container memory peaks/OOM counters.
3. Repeat identical Russian text singly and within a batch. Check one finite,
   nonzero 1024-element vector per input and L2 normalization. Compare repeated
   vectors using a recorded numerical tolerance, not bitwise equality.
4. Repeat generation while indexing at the maximum allowed batch/concurrency and
   maximum accepted input length. Include overload and overlong-input rejection.
   Record throughput, latency, memory peaks, errors and cgroup OOM counters for
   both services. A single successful short request does not establish OOM safety.
5. Verify access from the backend network and failure from user/Internet paths.
   Inspect actual port mappings, proxy routes and network membership. Restart the
   service and repeat the dimensionality check with the same fingerprints.

Reranking remains disabled until this baseline passes. An optional
`Qwen/Qwen3-Reranker-0.6B` pilot requires its own revision/license/runtime pin;
embedding support in TEI does not establish support for that reranker's scoring
protocol. Rough weight-only estimates for a 0.6B model are 1.2 GB at 2 bytes per
parameter or 2.4 GB at 4 bytes, excluding all runtime/activation overhead.
These estimates are not allocations or measurements. Measure query/document pair
lengths, candidate counts (start with 5, then 10 and 20), throughput, p95 latency,
RAM/VRAM peaks and generation degradation against a labeled retrieval corpus.
Enable only after an explicit quality/resource decision; no GPU sharing is enabled
by this plan. Record the chosen workload and acceptable degradation before testing.

Store operational evidence outside Git without document text, vectors, credentials
or raw provider errors. Retain configuration/model fingerprints and numeric results.

## Remaining subtasks and acceptance

1. **Previously implemented:** model pin, resource plan and integration handoff.
2. **Implemented, current review:** verified snapshot preparation and pinned CPU
   image, isolated service profile, limits, health, deadline/input enforcement and
   restart configuration. Real model startup remains untested.
3. **Pending:** operational probes and resource measurements with generation; decide reranker.
   Backend transport and index migration remain separate backend work.

- [ ] Deploy the pinned embedding revision/dimensions (metadata pin prepared here).
- [x] Configure internal endpoint, memory, timeouts and batch limits (implemented
  in subtask 2; deployed enforcement still needs host inspection).
- [ ] Verify coexistence; enable reranker only following measurements.
- [ ] Repeated text produces vectors of the expected dimensions.
- [ ] Indexing does not cause uncontrolled OOM of main inference.
- [ ] Endpoint is inaccessible directly to users/Internet and deployed config is saved.

## Verification recorded for subtask 2

2026-11-08: `scripts/test-embedding-deployment.py` passed 20/20 on Windows/Python
3.12.3, including resolved Compose configuration and loopback HTTP. The pinned
Python Linux container passed 20/20 selected artifact/gateway/HTTP/worker checks,
including real fork admission and SIGALRM across tokenization plus inference.
Those tests use synthetic vectors and files; no TEI/model execution is implied.
Existing regressions passed: model lock 7, preparation 21, DO-02 Compose/launcher 11,
server checks 15; metadata verification passed. The preparation suite includes
the existing model-lock cases. Server CI now invokes the new lock and test suite;
its remote result remains unverified until push.

| Requirement coverage | Synthetic evidence; operational limits |
|---|---|
| Snapshot integrity and publication | `test_corrupt_or_missing_artifact_is_rejected`, `test_semantically_wrong_config_rejected_even_with_matching_hash`, `test_preparation_plan_is_read_only_and_download_publishes_verified_snapshot`; real weights not downloaded |
| Token, batch and response contract | `test_exact_token_boundary_passes_overflow_never_runs_inference`, `test_invalid_model_batch_and_dimensions_do_not_contact_runtime`, `test_single_and_full_batch_preserve_order_and_normalization`; no real vector result |
| Authentication and private topology | `test_unauthorized_unknown_routes_and_large_payload_never_reach_runtime`, `test_private_network_no_gpu_or_published_ports`; deployed reachability pending |
| Deadline and overload | Linux `test_actual_alarm_bounds_combined_tokenization_and_inference`, `test_actual_two_worker_limit_rejects_third_request`; TEI compute cancellation is not claimed |
| Resource/restart configuration | `test_pins_limits_snapshot_and_restart_are_preserved`; no main inference OOM/coexistence or real restart acceptance |

## Sources

- [Pinned model card and license declaration](https://huggingface.co/Qwen/Qwen3-Embedding-0.6B/blob/97b0c614be4d77ee51c0cef4e5f07c00f9eb65b3/README.md)
- [Pinned model configuration](https://huggingface.co/Qwen/Qwen3-Embedding-0.6B/blob/97b0c614be4d77ee51c0cef4e5f07c00f9eb65b3/config.json)
- [Pinned pooling configuration](https://huggingface.co/Qwen/Qwen3-Embedding-0.6B/blob/97b0c614be4d77ee51c0cef4e5f07c00f9eb65b3/1_Pooling/config.json)
- [TEI v1.9.4 release](https://github.com/huggingface/text-embeddings-inference/releases/tag/v1.9.4)
- [TEI v1.9.4 CLI source](https://github.com/huggingface/text-embeddings-inference/blob/v1.9.4/router/src/main.rs)
- [TEI v1.9.4 Qwen3 implementation](https://github.com/huggingface/text-embeddings-inference/blob/v1.9.4/backends/candle/src/models/qwen3.rs)
- [Qwen reranker model card](https://huggingface.co/Qwen/Qwen3-Reranker-0.6B)
