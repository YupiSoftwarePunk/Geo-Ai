# Release handoff review

Record this review for the exact release being handed over. Keep the signed
review, inventory, notices, and protocol alongside the kit and image bundle.
The release owner approves distribution and use after the outstanding reviews
are complete.

## Artifacts and installation protocol

Record the Git revision as `git-<full-commit>`, the kit and source ZIP
SHA-256 values, both image config and manifest digests, the host and GPU
profile, Docker and Compose versions, the exact overlay order, and the model
manifest hashes. Record dates and results for each scenario.

| Scenario | Evidence to retain |
| --- | --- |
| Install and ingress | Image archive and loaded image checks, HTTP readiness, HTTPS frontend response, and applied migration IDs. |
| Functional baseline | Synthetic install result from the [isolated drill](operations-drill.md). |
| Backup and recovery | Encrypted archive SHA-256, successful readability check, restored migration IDs, and synthetic restore result. |
| Target acceptance | Public DNS and ACME verification, NAS backup and recovery, Qdrant restore or reindex results, Linux backup timer, and GPU deployment smoke checks for the selected profile. |
| Rollback | Previous and candidate revisions, recovery point, schema compatibility decision, and the result of the [rollback checks](release-rollout.md#record-the-isolated-drill). |
| Secret scan | Inputs and outcome of the [kit and image configuration scan](operations-kit.md#assemble-the-kit). Record any binary or image-layer checks separately. |

Record known limitations with the affected profile and the evidence needed
to close them. Mark failed or untested scenarios explicitly. The local drill
uses loopback API access, a self-signed certificate, cached models, and
synthetic data. Record any differences on the target host.

## Component versions and licenses

Use the actual release artifacts and selected Compose profile. The lockfiles
and image digests in the kit provide inventory inputs. Record a row per
component, including transitive and operating-system packages delivered
inside the images. Attach the resulting inventory and required notices.

| Component or package | Exact version and artifact | License evidence and notices | Use or distribution restrictions | Reviewer and result |
| --- | --- | --- | --- | --- |
| Component name | Package version, tag and digest, or model revision | License identifier and location of the shipped or upstream evidence | Intended corporate use, redistribution scope, and any conditions | Name, date, and result |

- Use the lockfiles for resolved NuGet and npm versions. Confirm package
  licenses and notices against the actual distribution and distinguish
  delivered frontend assets from build-only dependencies. Record any open
  advisory disposition separately.
- Resolve the operating-system packages and notices from each shipped image
  and any image used by the deployment profile. Record the Ubuntu snapshot
  for the backend. Check any independently bundled CUDA libraries against
  the redistribution terms for the exact versions.
- Record the pinned generation and embedding model revisions and their
  license evidence. For local Ollama, use the deployed manifest hashes and
  corresponding license blobs.
- Obtain the project owner’s distribution terms for the matching frontend
  and backend source. Obtain document owner approval for the intended uses in
  the [administration guide](customer-administration.md#approve-and-use-documents).
  Keep customer document records in approved storage.

## Section 16 delivery checklist

- [ ] Frontend and backend source ZIP and matching build instructions.
- [ ] Database diagram, EF snapshot, and migrations.
- [ ] Compose overlays, Nginx configuration, and secret-free templates.
- [ ] Model installation, update, and GPU setup instructions.
- [ ] Administrator guide, backup, recovery, and rollback runbooks.
- [ ] API reference and component interaction diagram.
- [ ] Completed component, version, and license inventory with notices.
- [ ] Installation protocol, test scenarios, and known limitations.
- [ ] Settings customers may change, permissions, and restart requirements.
