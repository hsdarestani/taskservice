# TaskService ERP Edition Stage 2

The [Synthetic Relay and portal contract](erp-relay-v1.yaml) is version 1.0.0-provisional. The [ERP ingress contract](erp-api-v1.yaml) retains its existing paths. The Stage 2 contract is for synthetic fixtures and requires separate operator approval per company.

| Requirement | Coverage | Partner work |
| --- | --- | --- |
| S-07 | One approved HTTPS origin per installation. A tenant-specific secret signs a short-lived request to the exact installation, tenant, customer, contact, role and operation. | Supply Relay URL and routing rules, key lifecycle, token issuance and key-binding protocol. |
| E-06 | The portal lists allowed PDF metadata, opens the PDF and streams the original bytes from ERP. Revocation and visibility are checked on each call. Outages return 503 to the document panel. | Confirm ERP document identifiers, rendering and download behavior, ownership checks and metadata limits. |
| E-07 and H-04 | Company administrators set document availability, information categories and allowed customer roles for each portal. Synthetic categories include invoices, quotes, reports and service information as PDFs. | Agree real category and field mappings, customer roles and the ERP's partner authorization contract. |
| E-12 | Verify possession of the synchronized email, require company approval with an explicit contact role, then issue the existing expiring invitation. Existing accounts must authenticate before linking. | Agree pilot company policy, company-side identity review, mail operation and retention. |

## Relay configuration

Set `Erp__Relay__Protocol=synthetic-v1` for the synthetic connector, then enable `Erp__Relay__Companies__<company-id>__Enabled` for the intended company. Both the operator gate and the company portal visibility policy must allow documents.

Put the exact HTTPS origin in `Erp__Relay__AllowedOrigins__0` and `Erp__Relay__Installations__<installation-id>__Origin`. For each bound tenant, set `Erp__Relay__Installations__<installation-id>__Tenants__<tenant-id>__TenantReference` to the synchronized ERP tenant reference and store an independent random 32-byte base64url secret at the same path under `Secret`. Keep these values in API-only secret configuration. No Relay token enters the browser. The outbound transport verifies TLS and connects only to public addresses resolved at connection time. It excludes redirects, proxies and cookies.

The signed proof is `base64url(UTF-8 JSON).base64url(HMAC-SHA256(secret, ASCII first segment))` using unpadded base64url. Claims bind the route IDs, external tenant reference, customer number, contact reference, role, allowed categories, operation, document UUID and expiration. The simulator verifies routing and signature before resolving the customer and document ACL. Proofs expire after 30 seconds. Production authentication and endpoints require a separately agreed contract.

List and PDF calls have total budgets of 9 and 12 seconds. The adapter makes at most two attempts on transport failures and 502, 503 or 504 while waiting for headers. The list returns up to 50 entries. The simulator returns a known content length, and TaskService streams PDFs of up to 16 MiB. Document handles expire after ten minutes and are scoped to the current tenant, customer grant and account. All document responses use private no-store caching. Any vendor document metadata and bytes stay outside TaskService storage.

## Registration and company approval

Enable `Erp__Onboarding__Companies__<company-id>__AllowSelfRegistration` for the intended company, with the existing onboarding and mail configuration. The company administrator must also enable access requests in the portal's feature policies. Use **Registration approvals** to review verified requests against the company's own records, then decline or authorize the specific ERP contact as primary or additional. An additional contact needs the existing additional-contact policy.

A syntactically valid public request always receives 202 while the policy is open. Only a unique active synchronized match can receive a verification link. Email verification uses a single-use 30-minute secret with only its digest stored in the registration row. A verified request waits for up to seven days. The admin decision queues the existing invitation, which separately authenticates existing accounts and enforces grant uniqueness. A disabled policy blocks redemption of invitations issued through this process. Old registration rows are pruned on new submissions after a 30-day retention window following expiry.

## Synthetic verification

The existing executable gains `--relay-simulator` and `--stage-two` modes. In CI, `ErpStageTwoRelayAndBrowser` starts the loopback HTTPS simulator with a temporary synthetic key and fixture. It reuses the portal's real HTTPS client sessions, disposable PostgreSQL, ERP ingress and held-mail capture. The fixture injects a pinned loopback transport in the test host. The application uses its public-address transport.

The journey checks permitted metadata and a downloadable PDF, denied customer and cross-tenant access, settings revision and category enforcement, ERP downtime and recovery, account enrollment, invitation replay, unauthorized linking, and existing-account sign-in before linking. The browser test captures documents, company settings and approval, and mobile registration. These are synthetic acceptance results. The ZIEMER production Relay and authorization contract remain pending.
