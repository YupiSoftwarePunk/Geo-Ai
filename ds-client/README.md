# ds-client

React application with TypeScript, Tailwind CSS, and Vite.

## Development

Requires Node.js 22.12+ or 24+.

```sh
npm install
npm run dev
```

Open the local URL printed by Vite (usually http://localhost:5173).

## Checks and production build

```sh
npm run lint
npm run build
npm run preview
```

## Routes and API boundary

Routes: `/chat`, `/guide`, `/account`, `/admin/accounts`. `/` and `/login`
open the guide after sign-in. A 401 or successful logout returns to `/login`
with an explanation, and the next sign-in opens the guide. Deep links, reload,
Back and Forward work. Visited
screens stay mounted to preserve draft messages when navigating. The admin
page mounts only for an admin; the backend remains responsible for authorization.
Unknown routes and denied admin routes show Russian messages.

`/admin/agents` provides an admin-only configuration editor and version viewer.
Create/edit name, description, instructions, all model parameters, source UUIDs,
tools, status, response format and assignments. Saving rereads the server result;
historical versions remain read-only. Field errors and conflicts retain input.
Navigation/reload warns before discarding drafts. Drafts remain in memory during
session rechecks and are cleared on identity/role revocation. The editor reads
current state before saving and requires review if it changed; atomic concurrent
write protection still requires server support. See [FE-07.md](FE-07.md) for
the complete checklist, error recovery and verification evidence.

Login validates required fields and blank usernames, blocks duplicate submits,
and clears and masks the password immediately on submission (including failed
attempts). Invalid credentials, network failures and server failures have
distinct messages. Credentials are sent only in the login POST body and are
not persisted in browser storage or application logs. Logout failure keeps the
session visible with an error so the user can retry server-side logout.
Successful logout and expiry unmount all user pages and cancel outstanding API
requests, removing drafts, history and account state before another sign-in.

Browser requests use the single Axios client in `src/api/client.ts` and the
same-origin `/backend` proxy. Set `VITE_API_BASE_URL` to a same-origin path only.
The development proxy target stays in the Vite server configuration, outside
the browser bundle. Production nginx already serves SPA fallback and proxies
the implemented backend routes. No internal service URL or key is needed in
the browser. Shared loading, empty and error components are in
`src/components/AsyncState.tsx`.

## Reproduce BE-02 success and failure without backend services

From this directory:

```sh
npm run dev:fixtures
```

Open `/__fixtures/success` on the printed Vite origin, enter a message and send
it to see the completed response. Open `/__fixtures/api-error` and send a
message to see the Russian API error and request ID; retry reloads history and
does not resend the message. `/__fixtures/empty`, `/__fixtures/user`,
`/__fixtures/login` and `/__fixtures/session-error` exercise empty chat,
non-admin access, login and a non-JSON proxy failure. For the login fixture,
use any nonempty login and the synthetic password `fixture-only-password`;
another password reproduces the invalid-credentials response.

The fixture middleware runs only with `--mode fixtures`. It reads
`../doc-reader.Tests/Fixtures/HTTP/current-api.json`, selecting responses by
their stable scenario IDs. The success/error histories come from the same
BE-02 file; a completed response is appended after sending. Role override and
proxy HTML are explicit browser-only cases. Normalized backend cookies are
never installed as real credentials. Unsupported calls fail with 501 rather
than reaching a live backend. This is a UI replay, not a stateful backend or
proof that planned routes exist. Planned contracts are not wired into the UI.

## Browser checks

Install the locked dependencies with `npm ci` and install Chromium once.
Run the suite from `ds-client` with `npm run test:e2e`.

```sh
npx playwright install chromium
npm run test:e2e
```

Playwright starts an isolated fixture server on port 5175. The suite uses
checked-in BE-02 responses and scenario-specific fixtures for sign-in, agent
selection, chat history, sources, Geologist tools and drafts, and administrative
operations. It covers model failure, empty responses, access denial and recovery.
The suite requires no database, model service or production credentials.

Open the HTML report with `npx playwright show-report`. Failed browser tests
show the assertion and step, with a screenshot and a trace of browser actions
and API traffic. The machine-readable report is `test-results/results.json`.
Frontend CI uploads the HTML report and test results as `frontend-browser-reports`.

### Browser and keyboard matrix

FE-18 verification on 2026-11-12 used the following Windows headless browsers
against the local fixtures. The desktop sizes are CSS viewport dimensions.

| Browser | Version | Desktop viewports passed | Supplemental narrow viewport passed |
| --- | --- | --- | --- |
| Google Chrome | 157.0.8103.78 | 1024×768, 1366×768, 1920×1080 | 390×844 |
| Microsoft Edge | 157.0.4341.46 | 1024×768, 1366×768, 1920×1080 | 390×844 |
| Playwright Firefox | 157.0 | 1024×768, 1366×768, 1920×1080 | 390×844 |

The checks cover keyboard sign-in and error recovery, account creation and
limits forms, long chat answers, horizontal keyboard scrolling inside tables,
and versioned source downloads. The narrow check also covers leaving the
navigation overlay with Escape and Tab.

With Chrome and Edge installed, run from `ds-client`:

```sh
npx playwright install firefox
npm run test:e2e:matrix
```

The matrix writes `playwright-matrix.local/html/index.html` and
`playwright-matrix.local/results/matrix.json`. The JSON records the launched
browser version for each case. The [Playwright browser guide](https://playwright.dev/docs/browsers)
describes the branded Chrome and Edge channels and the patched Firefox build.

The task did not supply an agreed browser list. The 390×844 viewport is a
supplemental responsive check because mobile support is desirable. Real mobile
devices, Safari, screen readers, and the deployed backend were outside this
verification. Firefox may shorten very long downloaded filenames. Source
access and version checks still apply to those downloads.

Production types derive from the OpenAPI snapshot; `npm run api:generate`
updates them and the build rejects stale generated output. See
`contracts/README.md` and `src/api/README.md` for contract maintenance.

The referenced `ТЗ ИИ11.docx` is not present in this repository. This frontend
was checked against the task checklist and the available BE-02 implemented
contract and fixtures; sections 2, 7 and 8 of the source DOCX remain unverified.
