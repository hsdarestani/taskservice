# ZIEMER ERP Edition release acceptance

The release candidate combines the completed ERP stages and keeps the existing Standalone Edition. See the [36-feature traceability matrix and partner decisions](erp-prospects-v1.md#coverage-of-all-36-feature-ids). The release evidence uses disposable synthetic data.

## Acceptance

Use the existing Stage 2 fixture with the release browser script. It runs one HTTPS portal backed by disposable PostgreSQL, the existing Relay simulator, and the existing synthetic connector in release acceptance mode. The company used for request exchange, Relay, self-registration, and prospect conversion stays the same throughout the journey. A separate company provides the negative tenant test and a sibling tenant supplies the bounded workload.

The journey verifies scoped installation registration and tenant provisioning, customer synchronization, invitation and authenticated intake while Relay is unavailable, queued delivery after reconnection, ERP acknowledgement and idempotent public status and reply, and live PDF retrieval. It continues through Stage 2 self-registration and Stage 3 conversion with the previously scoped security assertions. The browser checks the native platform administrator, ERP company administrator, invited customer, unconverted prospect, and Standalone administrator on representative desktop and mobile layouts.

For the deliberate local run, set `TASKSERVICE_ERP_RELEASE_BROWSER` to the absolute path of `v2/tests/erp_release_browser.py` along with the existing browser web root, output directory and disposable PostgreSQL configuration. Select `ErpStageTwoRelayAndBrowser`. The output contains five `erp-release-*.png` screenshots and `session-9-acceptance.json`. Mandatory GitHub validation retains its normal regression and browser fixtures.

## Bounded workload

The acceptance runs six sequential batches of 20 synthetic organizations with one contact per organization. It pulls six pages of two pre-seeded requests and reads the invited customer's request detail 36 times through its native session. Elapsed HTTP times and result counts are reported from the isolated fixture. PostgreSQL checks the 120 organizations and 120 contacts were written and that each of the 12 requests was leased once.

Capacity review uses the existing tenant-qualified customer and contact keys, tenant/customer request lookup, tenant-scoped outbox leases, partial ready-queue index, and bounded sync and pull pages. These are relevant to multi-company growth. The small sequential workload does not establish a production concurrency or capacity limit for 500 companies. Host memory, traffic distribution, worker throughput and ERP response times remain subject to operating measurements and Publisher preflight.

## Release handoff

The Publisher workflow [TaskService synthetic demo cutover](https://github.com/hsdarestani/publisher/actions/workflows/taskservice-v32-demo-cutover-20261129.yml) on `main` expects the merged source PR number and its exact green PR head in `tested_sha`. The current integration tree must match the source head tree. The protected environment approval, host capacity check, encrypted checkpoint, isolated restore, migration, running image and smoke checks remain part of the future dispatch.

Production Relay, customer and document mappings and partner authorization contracts still require approval. Passkeys, ERP service-area sync, and licensing automation remain deferred.
