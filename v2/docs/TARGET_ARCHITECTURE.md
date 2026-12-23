# TaskService target architecture

The existing ASP.NET Core 10 modular application serves four React and TypeScript portals. A matching worker process handles longer-running tasks from the same C# codebase. PostgreSQL 18 and EF Core persist service state, document metadata and durable work. The root Worker/D1 implementation remains the historical prototype and is retained for data continuity.

| Boundary | Implementation and operating requirements |
| --- | --- |
| Tenant and object access | Resolve an active tenant, set transaction-local context in `ServiceDb.ForTenant`, and verify permission on each object. Enforce composite tenant keys and FORCE RLS using restricted, separately provisioned runtime, worker and platform identities. Keep global, plan, company, branch, role and membership rules separate from identity grants. Tenant records must remain inaccessible to configuration-only platform accounts. |
| Identity | Separate secure, host-bound, HttpOnly workforce and customer sessions. Verify CSRF and same-origin writes. Native demo accounts and native platform TOTP support synthetic acceptance. Select and verify production IAM and recovery independently. The proposal recommends OIDC Authorization Code with PKCE and managed IAM. |
| Workflow | Explicit commands, strong revisions, conflict handling and stored idempotency results. Keep assignment, appointment, customer-visible status and technical evidence consistent. Use append-only versions and audit events for review and publication. |
| Conversations | REST is authoritative for messages and history. SignalR carries change cursors and rechecks session and room access. Extend catch-up and availability across network changes within the existing room model. Persist outbox work with its business change where a queued delivery is required. |
| Files and notifications | Keep immutable checksummed versions in private storage, require scan verdicts for quarantined uploads, and authorize/audit each download. Approve a separate customer-safe rendition before publication. Email and push convey a generic portal signal. Restrict SMTP and push delivery to verified environments and recipients. |
| External integrations | Versioned REST and OpenAPI 3.1. Use authorized tenant-bound machine credentials, minimal permissions, separately managed signing material, replay controls, mapping versions, bounded retry and reconciliation. Preserve the existing generic inbound inbox while adding the outbound contract and sandbox. |
| Release | Use GitHub Actions validation and Publisher's isolated TaskService operations. Validate exact image revisions for both API and worker, perform encrypted backup and isolated restore, verify readiness and scoped browser behavior, and use the existing application rollback path. Commercial release requires measured capacity and independent off-host recovery. |

## Data ownership

Page 24 of the November proposal describes a proposed mapping. Confirm the integrated column per tenant, connection, object and field group before enabling sync. Unconfirmed mappings stay disabled.

| Data object | Standalone owner | Integrated ownership boundary |
| --- | --- | --- |
| Portal account, request and chat | TaskService | TaskService owns the portal record and communications. Keep ERP linkage as a separate external reference. |
| Workforce membership, policy, branding and document access | TaskService | TaskService owns access and publication. An external identity provider may authenticate an account. |
| Customer master and commercial order | TaskService owns the portal contact and operational ticket | The authorized ERP owns agreed business master fields and commercial order data. |
| Schedule and assignment | TaskService | Select a single scheduler. A read-only customer projection can display confirmed slots from that scheduler. |
| Working time, consumed materials and work report | TaskService for its service operation | Agree which system authors each field group. If SCC is the source, retain its external version and use TaskService for publication. |
| Electrical assets, qualifications, inspections and calibration references | TaskService for standalone service evidence | Agree any imported master fields and references before enabling exchange. TaskService retains its reviewed inspection version and access records. |
| Invoice and corrections | Accounting system issues and corrects. TaskService stores an authorized original and download state. | ERP issues and corrects. TaskService carries the approved original, reference and publication state. |

SCC activation requires official edition-specific documentation, authorized test access, agreed fields and data owners, licensing and authenticated sandbox validation. The proposal identifies GAEB and DATEV as separate published exchanges. The roadmap makes no assumption that either exposes the required SCC service records.
