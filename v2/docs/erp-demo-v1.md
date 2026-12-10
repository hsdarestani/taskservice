# Synthetic ERP Edition demo

[Stage 2 coverage and synthetic verification](erp-stage-two-v1.md) include live ERP documents, portal visibility and existing-customer registration.

## Session 6 coverage

| Item | Demonstrated behavior |
| --- | --- |
| B-01 and S-01–S-04 | Platform lifecycle, edition, ERP installation, registration codes, mappings and latest synchronization timestamps. |
| E-01, E-02, E-08–E-11 and H-05–H-09 | Existing native access, scoped invitations, granted contacts and tenants, ERP admin launch and native administrator access. The inbox role sees only its allowed workspace sections. |
| H-01 and H-02 | Tenant administrators manage localized portal copy, logo, accent and the ordered catalog. Retire a topic to stop new submissions while preserving its historical identifier and label. Existing global and plan restrictions still apply. |
| E-04, E-05, S-05, S-06 and H-10 | The customer submits a request with an attachment while ERP is offline. The installation then retrieves it, acknowledges it and publishes a status and reply. The customer sees the reply in the existing conversation. Replays produce one acknowledgement and reply. |
| H-04 | The company workspace shows enabled portal features and uses existing release and access rules. ERP data classes and field-level release policies await agreement. |

Company portal settings live alongside ERP-owned tenant identity. The global `Erp__Portal__AllowEditing` setting controls delegation, with a per-company override at `Erp__Companies__<company-id>__AllowPortalEditing`. English and German copy, pilot categories and the demo identity are provisional. Partner signing, field mappings and status conventions remain governed by the [ERP API contract](erp-api-v1.yaml) and [onboarding contract](erp-onboarding-v1.md).

## Rehearsal and hosted cutover

CI runs `ErpPortalDemoJourneys` against a disposable PostgreSQL instance and native HTTPS client sessions. It reuses the onboarding connector and held-mail capture. The four images show the customer home, the mobile ERP reply, the company inbox and platform installation management.

For the existing synthetic host, use Publisher’s **TaskService synthetic demo cutover** workflow on main. Supply the TaskService PR merged into `codex/taskservice-v2-core` and its exact green PR head. The existing protected environment verifies the matching integration tree, backup, isolated restore, migration, running images and hosted smoke checks.

Before dispatch, an authorized Publisher operator must stage the ERP issuer, ERP access-token signing key, scoped management credential digest, native customer links and provisional onboarding policies in the synthetic host’s root-owned API configuration. Keep native platform MFA and `Mail__DeliveryMode=disabled`. Use a private held-mail capture restricted to synthetic recipients, following the [onboarding connector contract](erp-onboarding-v1.md#synthetic-smoke-and-coverage).

After the protected cutover, run the same connector with `TASKSERVICE_ERP_ONBOARDING=1`, `TASKSERVICE_ERP_DEMO=1`, a stable `TASKSERVICE_ERP_COMPANY_REFERENCE` beginning with `synthetic-`, and `TASKSERVICE_ERP_DEMO_STATE` in the operator’s private connector directory. The state file holds the synthetic installation key and must stay outside the portal, GitHub logs and shared artifacts. A successful rerun verifies the same installation, sample request and ERP reply. If setup stops before the state file is written, inspect the existing company and installation before retrying enrollment. Leave the existing Standalone demo at its current portal.

Use the existing platform MFA account, a company administrator provisioned through the scoped workforce invitation or signed ERP launch, and the synthetic customer created through captured mail. The operator distributes those three role-specific access paths privately. Use company administration to apply local portal branding and categories.
