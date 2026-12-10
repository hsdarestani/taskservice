# V4.0 release and recovery runbook

Use the existing Publisher release workflow and [operations documentation](../ops/README.md). Never substitute this guide for environment approval or improvise a lower gate.

## Release selection and preflight

1. Select the merged TaskService PR with successful CI for its exact source revision. Verify its tree matches the selected integration branch. Preserve the running API and worker revisions, their image digests, the deployment configuration and rollback references.
2. Obtain the current read-only [capacity evidence](https://github.com/hsdarestani/publisher/actions/workflows/taskservice-capacity-observation.yml). Verify sufficient host and aggregate TaskService reserve, individual service limits, scanner freshness, health, disk, I/O and backup readiness. The standard release requires more than 256 MiB both on the host and inside the TaskService group. Do not retry until all gates pass.
3. Use the existing off-host backup adapter for commercial releases. A separately authorized, synthetic-only host-local checkpoint may be used for the demo, with mail and Push held and dedicated test data. Never use that exception for customer data.
4. Build the image off-host via CI, perform the encrypted checkpoint and isolated restoration, then apply the reviewed migration. Verify exact API and worker revisions, scanner, health, public browser and authenticated isolated fixture journey before accepting the release. Retire the fixture after verification.

## Independent recovery rehearsal

The destination must be explicitly approved and mounted off-host. Verify the encrypted backup checksums and private recovery key custody independently. In a separate environment, restore the dump with matching roles and recover the protected Data Protection key archive. Verify scoped tenant and worker access, migration history, file integrity and quarantined-file handling. Record the restore duration, archive size, tested workload, actual target and independent recovery owner. The [Publisher recovery procedure](https://github.com/hsdarestani/publisher/blob/main/ops/taskservice/README.md) contains the detailed existing workflow and safety checks.

A local synthetic restore protects against some logical damage while the host remains accessible. It is not evidence of independent disaster recovery; keep a separately accessible recovery identity and approved off-host backup destination.

## Incident response and rollback

- Stop the affected release operation if any gate fails. Do not disable scanning, adjust limits without approval, or interrupt unrelated applications. Keep external delivery held on demo.
- Use Publisher's established rollback to restore the previous application images, then verify both services and public readiness. A compatible forward migration may remain in place; do not restore the live database blindly and discard later records.
- Preserve audit and logs with sensitive data omitted. Record the failed gate, time, current source and previous source, image and migration state, backup evidence, and whether rollback verified.
- If data recovery is required, restore to a separate disposable target first. Reconcile any post-checkpoint records and obtain data-owner authorization before changing live storage or routing.
- Escalate hardware, off-host recovery, external DNS and provider issues to their accountable owners. Retry only after the open gate has measured acceptance evidence.

## Commercial handover

Record the validated source revision, API and worker image digests, database migration, Publisher run, backup evidence and accepted matrix rows in the release record. Include the four role guides, [integration contract](INTEGRATION_API.md), [release notes](RELEASE_NOTES.md) and this runbook. Assign each outstanding acceptance item to the owner who can provide its evidence.

| Owner | Evidence for commercial activation |
| --- | --- |
| Operations | Production identity and recovery access, backup destination and independent key custody, tested recovery and observed capacity, alert delivery and escalation. |
| Product and customer | Signed scope and user acceptance, field and assistive-technology walkthroughs, approved support contacts and customer communications. |
| Data controller and safety specialist | Approved offboarding, transfer, retention and deletion procedures, with applicable inspection and document sign-off. |
| Integration partner and infrastructure owners | SCC contract and test access, agreed field ownership, recipient authorization, and delegated domain and certificate verification. |

Use the [current release evidence](V4_RELEASE_STATUS.md) and record each approval in the existing acceptance matrix before activation.
