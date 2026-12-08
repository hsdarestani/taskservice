# TaskService V4.0 release candidate status

Evidence checkpoint on 8 December 2026. Commercial acceptance is tracked in the [36-row acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md).

## Source and hosted revisions

| Item | Exact evidence |
| --- | --- |
| Latest verified hosted revision | API and worker `084ee85aaaf37a9461161793839f70975c40ee9b`, [Publisher 48018694428](https://github.com/hsdarestani/publisher/actions/runs/48018694428). The cutover verified the canonical product site, branded tenant portal, exact deployed asset and worker bytes, the encrypted checkpoint (7 seconds), isolated restore (2 seconds and 40 sampled private files), migration and hosted authenticated journey. The isolated fixture was retired. |
| Synthetic platform recovery | [Publisher 48106753185](https://github.com/hsdarestani/publisher/actions/runs/48106753185) verified the existing platform UUID, role and MFA after the documented password rotation. The recovery revoked prior sessions. The recovered platform account signed in with MFA and the isolated four-role rehearsal passed. The fixture was retired. |
| Validated product redesign | [TaskService PR #56](https://github.com/hsdarestani/taskservice/pull/56) merged as `414b0d5791db503c9a8db0619ba7b4204ad5aaa7` after [CI 48017408293](https://github.com/hsdarestani/taskservice/actions/runs/48017408293) passed all 64 tests and the image and restore checks at `084ee85aaaf37a9461161793839f70975c40ee9b`. [Publisher PR #190](https://github.com/hsdarestani/publisher/pull/190) validated and pinned that exact revision. |
| Previous verified hosted revision | API and worker `2c4de1367f4b1fb46740af2c28473d9bb3e8396c`, [Publisher 47690879007](https://github.com/hsdarestani/publisher/actions/runs/47690879007). The successful cutover repeated host-local encrypted checkpoint, isolated restore (40 file samples, 3 seconds, checkpoint 7 seconds), held mapping and company handover acceptance, scanner signature check and hosted role/inspection journey. |
| Concurrent chat and operational acceptance | [PR #55](https://github.com/hsdarestani/taskservice/pull/55), [CI 47691220200](https://github.com/hsdarestani/taskservice/actions/runs/47691220200) at `0fc4618d6b5dab81822d4c0c2efcd86e6938b7e3` (64 .NET tests passed), merged `b7b6337f2e546770b7b367d3eb1cf743b25e89dd`. This is isolated test evidence, not held-production or commercial acceptance. |
| Verified company handover inventory | API and worker `4bfbbc87cbdfcc361ade51c50d30fb2e3cb72f88`, [Publisher 47689800222](https://github.com/hsdarestani/publisher/actions/runs/47689800222). The synthetic company exercised explicit activation, administrator-only inventory download, request reference and policy withdrawal. |
| Verified keyboard and restore increment | API and worker `1c9eaa27b2fe92023fa25dd3075a8a5763242dc8`, [Publisher 47688937082](https://github.com/hsdarestani/publisher/actions/runs/47688937082). The demo passed keyboard navigation, the existing hosted suite and restored access checks for both integration mappings and privacy cases. |
| Recovered hosted synthetic release | API and worker `3b03e68aeb4f4fec5ad1cfcbbb4be35870cd2975`, migration `20261205003400_PrivacyCases`, [Publisher 47688403945](https://github.com/hsdarestani/publisher/actions/runs/47688403945). Synthetic acceptance completed, the fixture was retired and the verified images remained active. |
| Initial capacity failure | [47538585554](https://github.com/hsdarestani/publisher/actions/runs/47538585554) measured 190 MiB of slice headroom at the 192 MiB fixture gate. Publisher restored the preceding images. The first 2 GiB cutover [47687706199](https://github.com/hsdarestani/publisher/actions/runs/47687706199) cleared the memory gates and rolled back on a full-response archive comparison. [Publisher PR #185](https://github.com/hsdarestani/publisher/pull/185) corrected the hosted fixture before the successful retry. |
| Reconciled integration mapping | [PR #46](https://github.com/hsdarestani/taskservice/pull/46), exact source `fc5721fa0f99f2ade9a1e44db48037cf829aa4ab`, [CI 47551070793](https://github.com/hsdarestani/taskservice/actions/runs/47551070793), merged `a51fe8b956b92d473f7e27e65dd873773876cf83` |
| Mapping workspace and role guides | [PR #47](https://github.com/hsdarestani/taskservice/pull/47), exact source `808ad586ee0bdbcab31a95d5f8a0e35e944bed48`, [CI 47552114150](https://github.com/hsdarestani/taskservice/actions/runs/47552114150), merged `be9603223cc0e45d4b074b6651a5f0f5c075f22c`. The recovered release includes the workspace and verifies its held state. |
| Infrastructure evidence | [Publisher PR #183](https://github.com/hsdarestani/publisher/pull/183) and [trial 47687288414](https://github.com/hsdarestani/publisher/actions/runs/47687288414) verify the persistent 2 GiB allocation. |
| Off-host production preflight | [Publisher 48018694538](https://github.com/hsdarestani/publisher/actions/runs/48018694538) reached the baseline readiness gate with healthy containers and capacity measurements. This gate requires a non-demo session when `BACKUP_SCOPE=off_host`. The target advertises synthetic demo mode. Independent off-host recovery and production readiness remain open. |

The [product website](https://taskservice.smarbiz.sbs/) and [customer demo](https://taskservice.smarbiz.sbs/unternehmen/demo) passed hosted browser checks. The isolated hosted acceptance exercised all four roles using native sessions, and the [public visual evidence](https://github.com/hsdarestani/publisher/actions/runs/48018694428/artifacts/16148728092) records the verified live pages. The signed-in presentation capture and presenter-led browser rehearsal require authorized synthetic demo accounts. Physical-device testing and authorized external delivery are separate acceptance items.

See the [visual QA report](V4_VISUAL_QA.md), [security and privacy operating boundaries](SECURITY_PRIVACY.md), [release and recovery runbook](RELEASE_RECOVERY_RUNBOOK.md), and the Customer, Company administrator, Technician and Platform administrator guides for the evidence and operating handoff.

## ZIEMER presentation evidence

[Publisher 48119324817](https://github.com/hsdarestani/publisher/actions/runs/48119324817) verified the persistent **Elektroservice Rhein-Main · ZIEMER-DEMO** tenant on the pinned revision. The reference request is completed with an independently reviewed inspection and a downloadable customer PDF version 5. A second request is scheduled. Role access is verified through the hosted application interface, and demo delivery remains held.

The public desktop visuals were reviewed off-host. The mobile review used the 360 and 390 CSS-pixel hosted captures. [Publisher 48113143705](https://github.com/hsdarestani/publisher/actions/runs/48113143705) passed the hosted journey and timed out before the first Chromium context. The signed-in desktop and mobile review, live portal screenshots and the timed browser rehearsal still require normal sign-in by the authorized operators. See [visual QA](V4_VISUAL_QA.md) and the [demo runbook](DEMO_SCENARIO.md).

These documentation changes target the release evidence branch. The deployed application revision and the Publisher exact-source, backup and restore checks retain their current configuration.

## Acceptance counts

| Dimension | Evidence count |
| --- | --- |
| Implementation | 18 complete, 17 partial, 1 open (SCC) |
| Automated tests | 33 passed, 2 partial, 1 pending |
| Deployment evidence | 30 verified, 3 held, 3 pending |
| Acceptance | 22 synthetic, 10 externally dependent, 4 pending, 0 commercial |

## Capacity decision

Publisher persisted `MemoryHigh=1856 MiB` and `MemoryMax=2048 MiB`, with zero swap. The trial recorded about 667 MiB of slice headroom, 662–678 MiB of available host RAM and zero full memory pressure. It recorded six cumulative OOM kills at baseline and the same count after the trial. PostgreSQL, API readiness including ClamAV signatures, the worker, Publisher, Reimflow and FFM Aktuell passed. PWYW returned a pre-existing 502 during both checks.

The successful synthetic cutover verified 40 sampled file checksums and took two seconds to restore its isolated database. It measured about 858 MiB of migration headroom. The final observation measured about 554 MiB of TaskService slice headroom and 646 MiB of available host RAM, with the cumulative OOM-kill count still at six. Representative peak traffic, scanner reload and independent off-host recovery remain separate production evidence.

## Classification

| Class | Status |
| --- | --- |
| A — completed and verified | Synthetic core workflow, four portal entry points, scoped inspections and document publication, durable messaging, hosted brand/catalog, and the documented role and tenant boundaries. See each matrix row for evidence scope. |
| B — implemented, external acceptance pending | Controlled mail and Push transports; customer-safe protocol publication and native session foundations, whose professional, provider and physical-device approval remain separate. |
| C — explicit external dependencies | SCC contract/access/ownership (ZIEMER); production hosting and capacity (infrastructure owner); independent backup destination and key custody (operations owner); authorized SMTP/Push recipients, real DNS/TLS and identity provider (environment owners); inspection and data-retention policies (qualified specialist and data controller). |
| D — internal work remains | Complete effective policy coverage, remaining integration contract checks and the hosted partner sandbox, broad accessibility coverage, operational alert verification and a full acceptance campaign. The row-specific evidence in the matrix records the validated synthetic scope. |

Existing deployment safeguards remain in force. Do not select commercial or real-customer activation until the applicable rows carry their required evidence.
