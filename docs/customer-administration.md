# Customer administration

Sign in with a provisioned administrator account over the configured HTTPS
address. Use the administration screens or the corresponding authenticated
API. State-changing API requests require the session cookie and a CSRF token
obtained after login. [API reference](../doc-reader/OpenApi/Api.md)

## Settings customers can change

| Area | Who can change it | Effect |
| --- | --- | --- |
| Maximum document file size | System administrator | Positive size in bytes. Set a limit before registering, refreshing, or downloading document bytes. |
| Inference deadline | System administrator | 1–2,147,483 seconds, including queue and retrieval time. |
| Concurrent document jobs | System administrator | Positive shared concurrency limit across workers for the same database. |
| Users, roles, groups, and departments | System administrator | Controls administrative capabilities and organizational scope. Review memberships after staff changes. |
| Document and source assignments | System administrator and delegated roles within scope | Controls which accounts can use each resource. Test access using both an assigned and an unassigned account. |
| Agent configuration | System administrator | Controls instructions, available tools, knowledge sources, and access. Publish changes as a new version. Existing chats retain their pinned version. |

The three system settings use `GET /api/admin/settings` and
`PUT /api/admin/settings`. Send all three fields on update. A null value
clears that override. Changes apply to new operations without a restart.
See [system settings](../doc-reader/OpenApi/Api.md#настройки-и-статус-системы--реальные-операции)
and [agent configuration](../doc-reader/OpenApi/Api.md#администрирование-агентов-и-версии).

Deployment operators manage host ports, TLS and secrets, storage and database
connections, model identity, GPU allocation, and search configuration. Record
these changes with the deployment, and follow the [rollout
procedure](release-rollout.md) when they require a restart or reindex.
[Deployment settings](../doc-reader.Infrastructure/Configuration/ModelAndStorage.md)

## Approve and use documents

1. Have the customer’s document owner record the approved library, sources,
   permitted users or groups, and retention period. Confirm permission for the
   intended corporate use, including indexing, extracting and quoting
   excerpts, passing them to the configured model, and retaining derivative
   data or backups. Keep the permission or applicable license with the
   customer’s records. Refer unclear rights to the document owner before
   adding the file.
2. Place the approved original in the library. Register it with the file
   selector, assign access and knowledge sources, and refresh to build the
   search index. Verify the job status, authorized download and citation,
   and denial for an unassigned account. An administrator role by itself
   does not grant access to all documents.
3. After a new version or access change, repeat the access checks and
   refresh the document if needed. When approval expires, revoke access or
   disable the record. Coordinate removal from the library, index, archived
   versions, and retained backups with the document and storage owners.

Use the [user administration guide](../doc-reader.Application/Services/UserAdministration.md),
[document operations](../doc-reader.Infrastructure/Documents/README.md), and
[backup and recovery procedure](operations-kit.md#back-up-recover-and-roll-back)
for the detailed commands and role requirements.
