# GitLab frontend/backend merge

Merged on 2026-11-01 into `yarik.fomin/frontend-dev`.

- Frontend parent: `bd1fef23ddcdde8a8735252eb9906d0da1e8a2bc`.
- Backend parent: `gitlab/deniska.plotnikov/backend-dev`,
  `5b1784eb57a26dadd36b251939895997f3aab54b`.
- Remote: `https://150.241.115.42/interns/geo-ai.git`.
- Shared base: `63cb5cf320c78236fc1dc6ad46dad47f05ecb664`.

The requested `deniska.plotnikod/backend-dev` name does not exist on this remote;
the matching published branch is `deniska.plotnikov/backend-dev`.

## Reconciled behavior

| Area | Result |
| --- | --- |
| Backend features | Preserved agents and pinned versions, assigned knowledge sources, document catalog/downloads, groups and role catalog, departments, processing jobs, audit reads, database migrations, and their authorization checks. Existing fixture endpoints remain explicitly marked as fixtures. |
| Frontend | Preserved navigation, account administration/history, login/logout/session handling, chat history, streaming replies, error states, markdown, and password controls. Refreshed generated API types from the merged backend's tested OpenAPI document. All five backend roles have labels and creation options; auditors are not offered unauthorized chat navigation. |
| Text generation | Combined the new application transport contract and OpenAI-compatible local inference client with Ollama workers, configurable thinking, cancellation, and streamed deltas. No old parallel generation implementation is left alongside the new transport. OpenAI-compatible responses retain their existing full-response transport and can be delivered as one delta. |
| Authorized streaming | Checks session, chat ownership, history dependencies and document access before emitting deltas. Revocation returns 403 before streaming, or an error event after streaming starts. A revoked partial answer is discarded. An interrupted authorized stream retains its prefix and document dependencies. Completed messages include authorized download links. |
| Concurrent RAG | Retains scoped document/version vector filters and stable index IDs. Retrieval produces a request-local prompt/source snapshot and releases its gate before generation, allowing independent users to generate concurrently. |
| Startup/deployment | Preserved private networks, secret-file delivery, HTTPS/proxy trust, CPU/GPU settings, local model supervision and all new session/login settings. Shared secret and forwarded-header helpers replace duplicate setup. EF tooling loads only its database secret. The obsolete API-layer EF factory remains removed. |
| Operator documentation | Updated the clone URL and document instructions: files require registration and explicit access; changed files require refresh. |

## Validation

| Requirement | Evidence |
| --- | --- |
| Combined backend builds and existing checks pass | `dotnet test doc-reader.slnx --nologo --logger "trx;LogFileName=gitlab-merge.trx" --logger "console;verbosity=quiet"`: **526 passed, 0 failed, 141 skipped**. TRX XML parsed; all 667 discovered cases accounted for. |
| Authorized completion includes document links and streams before generation finishes | `ChatMessageHttpTests.StreamingReplyArrivesBeforeGenerationCompletes` |
| Access revocation cannot emit more tokens or retain a private prefix | `ChatMessageHttpTests.StreamingRevocationBlocksFurtherDeltasAndDiscardsStoredPartial`, both before-first-delta and after-first-delta cases |
| Interrupted authorized streams retain their prefix and document dependencies | `ChatMessageHttpTests.StreamingFailurePreservesPartialReplyAndReportsRequestId`, with and without documents; `StreamingCancellationPreservesPartialReply` |
| Independent generation and retrieval snapshots remain concurrent | `ConcurrentGenerationTests.IndependentModelWorkersReceiveOverlappingGenerations`; `DocumentGenerationOverlapsAndKeepsEachRetrievedSnapshot`, conversation and query cases |
| Frontend remains compatible | `npm run api:generate`, `npm run build`, `npm run lint`, `npm run test:e2e`: successful; **21 browser tests passed** |
| Repository analyzers/formatting | `dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn`: successful |
| Setup retains credentials, secret paths, model/proxy settings and password boundaries | `pwsh -NoProfile -File scripts/verify-merge-setup.ps1`: successful with disposable fixtures and mocked Docker |

Docker Desktop's Linux engine was unavailable. The 141 skipped tests require
isolated PostgreSQL/Qdrant services; live migrations, container startup, GPU/model
inference and deployed TLS were not verified. No application database or existing
container storage was changed. No push or merge request is part of this merge.

## Backend branch verification, 2026-11-01

`deniska.plotnikov/backend-dev` pulled `origin/yarik.fomin/frontend-dev`
from `5b1784e` to `017df20` by fast-forward. No conflicts or new merge commit;
the backend parent is preserved. No commit or push was made during verification.

One integration defect was found and corrected with Denis's approval:
`ChatPage` sent a hidden `contextTokens=1000000`, while the real request DTO
accepts 1024–4096. The UI now omits this optional field and uses backend context
configuration. The browser regression checks the actual outgoing message body.

| Check | Actual result |
| --- | --- |
| `dotnet test doc-reader.slnx --configuration Release --logger "trx;LogFileName=frontend-merge-audit.trx" --logger "console;verbosity=quiet"` | 526 passed; 141 PostgreSQL tests skipped in this run and executed separately below |
| `pwsh -NoProfile -File doc-reader.Tests/scripts/smoke-database.ps1` | 141 passed, none skipped; disposable PostgreSQL/Qdrant, synthetic inference |
| `dotnet format doc-reader.slnx --no-restore --verify-no-changes --severity warn` | Passed |
| `pwsh -NoProfile -File scripts/verify-merge-setup.ps1` | Passed using temporary configuration and mocked Docker |
| Frontend `npm ci`, `npm run build`, `npm run lint` | Passed after installing the updated lock-file dependencies; build includes API type consistency check |
| Frontend `npm run test:e2e` | 21 passed after installing Playwright Chromium; tests use the fixture server, not deployed inference |
| `git diff --check` | Passed |

Authorization is unchanged: an administrator can use their own chats but cannot
read another user's conversations. `AccountService.GetChatsAsync/GetMessagesAsync`
enforce the current user ID; `ChatOwnershipHttpTests` and
`PostgresChatOwnershipTests` cover all five roles, including the administrator.
The frontend now offers the account-history button only for the signed-in
administrator's own account. The Accounts page and README describe the same
ownership restriction; backend ownership checks remain in place.

Remaining limits and follow-up:

- `npm audit --json` reports one high advisory in transitive `follow-redirects`
  (`GHSA-mrwp-f3q8-3g9p`). Dependencies were not updated during this integration fix.
- Merged runtime configuration defaults to two managed Ollama workers for
  Qwen3.5. Actual memory use, model inference and concurrent runtime behavior
  require a hardware test; synthetic concurrency tests do not prove capacity.
- Existing application/frontend containers were healthy when inspected, but were
  not rebuilt. Their status is not verification of this newly merged code.
  No application database, credentials, persistent storage or model weights were changed.
