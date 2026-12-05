# TaskService V4.0 release candidate status

Evidence checkpoint: 5 December 2026. This is a working release checkpoint, not a declaration of final internal or commercial completion. The [36-row acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) remains authoritative; counts are not a separate scoring system.

## Source and hosted revisions

| Item | Exact evidence |
| --- | --- |
| Last verified hosted synthetic release | `c7c5c68b5e13c06a70362a3d830523fa7d798730`, [Publisher 47537945347](https://github.com/hsdarestani/publisher/actions/runs/47537945347) |
| Failed later cutover | Source `ca1c8896376d268cd3018a3e067aa17a0a7fd0f0`, [47538585554](https://github.com/hsdarestani/publisher/actions/runs/47538585554): fixture provisioning at 190 MiB below the 192 MiB floor; previous application images restored and verified |
| Reconciled integration mapping | [PR #46](https://github.com/hsdarestani/taskservice/pull/46), exact source `fc5721fa0f99f2ade9a1e44db48037cf829aa4ab`, [CI 47551070793](https://github.com/hsdarestani/taskservice/actions/runs/47551070793), merged `a51fe8b956b92d473f7e27e65dd873773876cf83` |
| Mapping workspace and role guides | [PR #47](https://github.com/hsdarestani/taskservice/pull/47), exact source `808ad586ee0bdbcab31a95d5f8a0e35e944bed48`, [CI 47552114150](https://github.com/hsdarestani/taskservice/actions/runs/47552114150), merged `be9603223cc0e45d4b074b6651a5f0f5c075f22c`. Hosted deployment of this revision awaits capacity. |
| Infrastructure evidence | [Publisher PR #180](https://github.com/hsdarestani/publisher/pull/180), [PR #181](https://github.com/hsdarestani/publisher/pull/181) and [valid snapshot 47552148015](https://github.com/hsdarestani/publisher/actions/runs/47552148015) |

The public [customer demo](https://taskservice.smarbiz.sbs/unternehmen/demo) was inspected in a browser: it rendered the four role entries, service catalog, language and appearance controls, and a customer account gate when choosing a service. This does not constitute a fresh authenticated acceptance campaign or physical-device validation. External delivery remains held.

See the [visual QA report](V4_VISUAL_QA.md), [security and privacy operating boundaries](SECURITY_PRIVACY.md), [release and recovery runbook](RELEASE_RECOVERY_RUNBOOK.md), and the Customer, Company administrator, Technician and Platform administrator guides for the evidence and operating handoff.

## Acceptance counts

| Dimension | Evidence count |
| --- | --- |
| Implementation | 18 complete, 17 partial, 1 open (SCC) |
| Automated tests | 32 passed, 3 partial, 1 pending |
| Deployment evidence | 30 verified, 2 held, 4 pending |
| Acceptance | 22 synthetic, 9 externally dependent, 5 pending, 0 commercial |

## Capacity decision

The 18:11 UTC [read-only snapshot](https://github.com/hsdarestani/publisher/actions/runs/47552148015) emitted its explicit completion marker. Host total was 3,945,036 KiB (3.76 GiB), host available 748,652 KiB (731 MiB), and swap was absent. All four TaskService containers were running/healthy; `memory.pressure` instantaneous averages were zero in the host and slice. I/O pressure `full avg10` was 0.10 on the host and zero in the slice. These are point-in-time samples and cumulative kernel peaks, not a new load benchmark.

| Scope | Current MiB | Recorded peak MiB | Limit MiB |
| --- | ---: | ---: | ---: |
| Service-group slice | 1,406 | 1,502 | 1,536 |
| Scanner | 962 | 1,164 | 1,344 |
| API | 179 | 183 | 256 |
| Worker | 119 | 142 | 256 |
| PostgreSQL | 128 | 320 | 320 |

The group held about 106 MiB of inactive file memory and had six cumulative OOM kills. Scanner anonymous memory remained about 947 MiB. Database size was 23.16 MiB, and the database and image filesystems each showed about 57.42 GiB free. There were 23 exactly named isolated inspection fixtures, zero active, with 59 requests; deactivation preserves historical records. No record or fixture was deleted.

The current 1,536 MiB limit is the immediate release blocker, with physical-host reserve limiting a larger allocation. A candidate 2,048 MiB slice leaves 546 MiB at the measured historical peak but must not be approved solely from a single snapshot. The existing per-container caps plus migration budget total 2,432 MiB. Recommend a dedicated 8 GiB host or authorized upgrade to equivalent capacity for commercial growth; a smaller trial requires measured co-host reserve and proven safe rollback. Acceptance requires sustained host and slice reserve above 256 MiB throughout representative load, scanner reload, migrations, backup and isolated restore, with unchanged malware and unrelated-service protections.

## Classification

| Class | Status |
| --- | --- |
| A — completed and verified | Synthetic core workflow, four portal entry points, scoped inspections and document publication, durable messaging, hosted brand/catalog, and the documented role and tenant boundaries. See each matrix row for evidence scope. |
| B — implemented, external acceptance pending | Controlled mail and Push transports; customer-safe protocol publication and native session foundations, whose professional, provider and physical-device approval remain separate. |
| C — explicit external dependencies | SCC contract/access/ownership (ZIEMER); production hosting and capacity (infrastructure owner); independent backup destination and key custody (operations owner); authorized SMTP/Push recipients, real DNS/TLS and identity provider (environment owners); inspection and data-retention policies (qualified specialist and data controller). |
| D — internal work remains | Complete effective policy coverage, auditable tenant handover and privacy lifecycle, final integration contract compatibility and runnable sandbox acceptance, broad accessibility and portal polish, monitoring and representative writes/load, and final acceptance campaign. These rows cannot be promoted merely because part of them was tested. |

Existing deployment safeguards remain in force. Do not select commercial or real-customer activation until the applicable rows carry their required evidence.
