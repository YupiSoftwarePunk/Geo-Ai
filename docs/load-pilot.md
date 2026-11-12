# DO-11 load pilot

The acceptance target remains Ubuntu Server with two RTX 3090 GPUs and the
pinned vLLM deployment. The local pilot uses one RTX 3060 with 12 GiB VRAM to
validate the procedure and collect local measurements. [Target deployment](../deploy/VllmDeployment.md)

## Proposed target profiles for review

| Profile | Traffic | Background indexing |
| --- | --- | --- |
| Baseline | One in-flight request per prompt class, with cold start and warm requests recorded separately | None |
| Concurrent | Warm runs at 2 and 4 in-flight requests, with model-only and grounded requests reported separately | None |
| Mixed | Repeat the concurrent profiles using a separate, already indexed corpus for grounded queries | Refresh a fixed, disjoint corpus and verify job overlap |
| Overload | One bounded burst with concurrency equal to the active inference limit plus queue capacity plus one | None |

Agree on the prompt classes, prompt and output budgets, document formats and
sizes, corpus hashes, and repeat count before running these profiles on the
target. As a starting point, run three repetitions of the same warm workload
with at least 30 requests per profile. Keep the request count fixed across
concurrency comparisons. Review whether the measured p95 is stable before
using it as a threshold. Record model and embedding revisions, GPU and driver
inventory, container image IDs, app revision, effective admission and index
worker settings, and whether other processes used the GPUs.

## Run an isolated workload

Use a disposable backend and synthetic data. The driver creates a new chat for
each request before measurement and submits refresh jobs only for document IDs
listed in the profile. Use a direct private API endpoint that exposes the chat
and admin routes. Loopback HTTP is supported for a local test with HTTPS auth
disabled. Use trusted HTTPS for other hosts. Start with an empty indexing queue.

1. Prepare a pilot chat account and a pilot operator. The operator needs
   access to `/api/admin/status` and explicit assignment to the sources that
   contain refresh documents. One test admin can fill both roles for a simple
   model-only pilot. For grounded profiles, give the reader access to the
   already indexed corpus and reserve the refresh corpus for the operator.
2. On the GPU host, record `nvidia-smi -L`, the driver version, container
   image IDs and runtime versions. Capture a baseline using the
   [diagnostics collector](diagnostics.md) with the deployment's Compose overlays.
3. Create a JSON profile like the example below. The document IDs come from
   registration through `/api/admin/documents`. Use a source assigned to the
   operator and omit both indexing fields for runs without refresh jobs.
   See the [BE-02 API contract](../doc-reader/OpenApi/Api.md).

   ```json
   {
     "requests": 8,
     "concurrency": 2,
     "useDocuments": false,
     "contextTokens": 2048,
     "prompts": ["Give three short practical steps for checking the clarity of a synthetic water sample. Do not include a preamble."],
     "knowledgeSourceId": "11111111-1111-4111-8111-111111111111",
     "refreshDocumentIds": ["22222222-2222-4222-8222-222222222222"]
   }
   ```

4. Run the driver with Python 3.10 or newer from the GPU host so `nvidia-smi`
   samples refer to the measured deployment. Keep the profile and report
   together. Keep the pilot password files in a protected directory.

   ```bash
   python3 scripts/run-load-pilot.py --base-url "$PILOT_URL" \
     --username "$PILOT_READER" --password-file "$PILOT_READER_PASSWORD_FILE" \
     --operator-username "$PILOT_OPERATOR" --operator-password-file "$PILOT_OPERATOR_PASSWORD_FILE" \
     --profile profile.json --timeout 120 > profile-result.json
   ```

   Omit the two operator options when using the same account for both roles.
   On Windows, use `py -3.12` in place of `python3`.

The driver records elapsed time from submission to the first nonempty NDJSON
delta and to the terminal event. A delta can contain multiple model tokens.
The samples measure end-to-end latency, including backend admission and API
work. The indexing submitter uses a separate worker from the chat pool.
Record provider TTFT separately using the deployment's streaming probe
if needed. Inspect HTTP and stream errors even when the driver exits normally.
For grounded runs, compare grounded completions to successful responses. A
successful fallback can return without invoking the model when evidence is absent.

The GPU readings are sampled roughly once a second. They measure device-wide
memory, including other processes, and can miss short peaks. The API reports
queued and processing **indexing** jobs. Use the inference admission error
codes to distinguish overload and queue timeout. The current diagnostics
collector's persisted counts cover recorded message requests and do not give
live inference queue depth. Treat a mixed profile without observed job
overlap as inconclusive and rerun with a larger refresh corpus or longer traffic.

## RTX 3060 pilot on 2026-11-13

The pilot used Windows Docker Desktop with a Linux engine (Docker 29.8.2), an
AMD Ryzen 5 5600X, 12 logical CPUs and 15.6 GiB of Docker memory. The GPU was an
RTX 3060 with 12,288 MiB and driver 610.88. The local desktop also used GPU
memory. The first sample before loading the model was 1,748 MiB.

The backend was published from `0a50aa46bd2e799439e8ce15996ae2e132d2f5c1`
and mounted into the local runtime image
`sha256:2f83188b194befb35d572289cc5b2639583cac77d9e5a4b8030d57cecd371321`.
The disposable network used PostgreSQL 18.6 and Qdrant 1.19.1. Ollama 0.40.8
shared the backend network namespace and listened on loopback. `ollama ps`
reported 100% GPU offload for `qwen3.5:4b` and `nomic-embed-text:latest` once
both were loaded. Their local manifest SHA-256 values were
`e0b8c85c75aad2573ff49bec177ebb1013772fba665a53d64c04266439a2222d`
and `8688dbc0926c1dfdc1b8b7489034e1fedb06f6ac66472dd2d7f0ed6d7d23ba29`.

The local settings were one Ollama parallel slot, one backend inference slot,
two queued requests, a 30-second queue timeout, a 120-second request
deadline, one indexing worker, a 2,048-token request context, and a 96-token
output limit. The prompt was the model-only prompt shown above. The refresh
corpus was 12 generated UTF-8 text files with 50 lines each and 90,084 bytes
total on Windows. File `pilot-II.txt` used this line pattern with `i` from 1 to
12 and `j` from 1 to 50.

```text
Synthetic borehole BH-i interval j. The test aquifer is fine sandstone. Pilot marker DO11-i-j. This generated record is for indexing verification.
```

Use `requests` and `concurrency` from the table to reproduce the profiles.
Run `1/1` first on a fresh runtime and omit refresh IDs except for the mixed
runs. Reproduce the control by issuing one refresh with no chat traffic and
waiting for the job to complete. Repeat the mixed run with both models loaded.

| Run | Requests / concurrency | Chat outcomes | First chunk p50 / p95 (s) | Total p50 / p95 (s) | Successful chats/s | Peak sampled GPU MiB |
| --- | ---: | --- | ---: | ---: | ---: | ---: |
| First request | 1 / 1 | 1 completed | 66.266 / 66.266 | 67.750 / 67.750 | — | 5,444 |
| Warm baseline | 6 / 1 | 6 completed | 0.203 / 0.219 | 1.344 / 1.625 | 0.715 | 5,471 |
| Warm concurrent | 8 / 2 | 8 completed | 1.656 / 1.781 | 2.969 / 3.062 | 0.696 | 5,488 |
| Overload | 12 / 4 | 3 completed, 9 HTTP 503 `inference_overloaded` | 1.890 / 3.172 | 2.984 / 4.515 | 0.660 | 5,469 |
| Mixed, both models warm | 8 / 2 | 8 completed | 1.765 / 1.938 | 2.907 / 3.094 | 0.687 | 6,064 |
| Mixed, embedding model reloaded | 8 / 2 | 8 completed | 1.609 / 2.812 | 2.859 / 3.812 | 0.650 | 6,058 |

An initial mixed attempt returned `processing_failed` for all 12 indexing
jobs. It shared an executor between chat and refresh submissions, which
allowed the configured chat concurrency to be exceeded after enqueueing. The
driver now uses separate pools. An indexing-only control successfully indexed
one of the same files in 24.7 seconds and created the Qdrant collection. The
generic job error leaves the cause of the initial failures undetermined.

With separate pools, both mixed runs showed indexing overlap and completed
all 12 refresh jobs. Each sampled a peak of 11 queued and one processing job.
The second run unloaded only `nomic-embed-text:latest` in the disposable
Ollama container. It reused the existing Qdrant collection and corpus.

Latency percentiles use completed chats only and the nearest-rank method.
These small, single-run samples with one repeated prompt characterize this
local configuration. Fault recovery, target thresholds, and grounded
load profiles remain to be verified.
