# Implemented backend contract

`openapi.v1.json` is a checked-in snapshot of the merged backend generated document
(`doc-reader.Tests/bin/Release/net10.0/OpenApi/v1.json`, also published as
`backend-openapi-v1`). It describes implemented operations only. The frontend
uses its DTO schemas for generated TypeScript; UI-only query parameter types
remain in `src/api/types.ts`.

When the backend contract changes, take `openapi.v1.json` from the
`backend-http-contract-v1` CI bundle for the same revision as
`doc-reader.Tests/Fixtures/HTTP/current-api.json`, copy it here, and run:

```sh
npm run api:generate
npm run build
npm run test:e2e
```

Review the schema and generated diff together. Do not substitute the planned
schema or infer that planned routes are implemented. Browser fixtures read the
repository's implemented HTTP fixtures directly; no duplicate fixture payloads
are shipped to production.
