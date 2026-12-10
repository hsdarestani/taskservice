# TaskService ERP Edition prospect access

Session 8 adds Stage 3 prospect intake, review, forwarding, and conversion. The [ERP API contract](erp-api-v1.yaml) is version 1.4.0-provisional. The workflows were designed for synthetic verification, pending partner decisions.

## Portal workflow

An authorized company administrator enables public prospect requests under **Feature policies**. The portal uses the current company service catalog and the existing intake, photo limits and scan queue. Public access starts disabled. Intake uses the normal request endpoint with `prospect: true`, an idempotency key and the existing CSRF flow. An IP limit, a three-request daily bound per normalized address and a tenant-wide hourly bound apply. An existing-customer email receives the same intake response as a new email.

The same 24-hour, single-use request claim proves ownership of the submitted email. The link opens the prospect confirmation page. The customer sets a password for a new native account or signs into their own existing account. The customer can track and use the existing customer conversation for the verified request. A prospect identity carries no ERP customer grant.

Company reviewers can filter the normal inbox by origin and disposition. **Accept** keeps the request in the portal when forwarding is manual. **Forward to ERP** queues it through existing delivery leases. With forwarding on acceptance enabled, those steps occur together. Review requires an administrator by default. Company administrators may delegate review to their service staff. Rejection and spam stop forwarding and close new customer replies. Verified requests and status history remain readable to their owner until an eligible anonymization is performed.

## Conversion and reconciliation

1. The ERP pulls an accepted prospect request, marked with `origin: prospect`, and acknowledges its stable request ID under the tenant.
2. The assigned installation synchronizes the real ERP customer and the relevant contact with the existing customer synchronization API. It can reuse a synchronized customer. Synchronization alone grants no access.
3. A tenant-wide administrator confirms the target customer number, contact reference and explicit role on the request. The portal validates the verified native account, the exact synchronized contact email, and any prior grants. An email match by itself never approves a conversion.
4. The assigned installation reads the approval from `GET /api/erp/v1/tenants/{tenantId}/requests/{requestId}/prospect-conversion`. It submits that approval ID and the acknowledged ERP request reference to the same path via POST. The existing installation token must carry the request and user scopes.
5. The portal confirms the current approval and contact, creates the exact scoped grant, or reuses the already active identical grant. An exact completed replay returns `duplicate` without changing records. A competing grant or superseded approval returns a conflict. An account with a different grant is handled through the established invitation and access management process.

The original request keeps its native owner, message references, attachments and audit history. Access to that history remains restricted to its original owner and authorized company staff after conversion. New customer requests can use the current ERP grant. Customer contact data remains qualified by tenant and customer record.

## Retention

Retention has no default period. An authorized administrator can configure an approved period of one to 3,650 days and explicitly anonymize up to 25 eligible records per action. The cutoff starts at rejection or spam classification, or at creation for unverified requests. The action removes the request's content, contact fields, claim, photos, conversation content and related queued mail or scans. It keeps a non-customer-visible request tombstone and an audit record. It skips records with a hold, privacy case, active related lease, or ERP forwarding. Native accounts and customer grants use their existing lifecycle. Backups and delivered email follow their separate retention policies.

Production use depends on ZIEMER approval of review roles, forwarding and status mapping, how ERP operators select or create a customer, the partner authorization contract, email delivery, pilot retention periods and legal holds.

## Synthetic verification

The existing connector runs the prospect journey with `smoke.mjs --prospects` against the disposable HTTPS portal. The test uses PostgreSQL, native sessions, the existing held-mail fixture and the ERP synchronization and delivery APIs. The connector checks default disablement, verification, manual and on-acceptance forwarding, new and existing customer conversion, replay, cross-tenant access, owner-only history and protected documents. The focused test also verifies scoped retention, attachment and conversation cleanup, holds and privacy case protection. Browser captures cover mobile intake, company review, and successful conversion.

## Coverage of all 36 feature IDs

| ID | Coverage through Session 8 | Open decision or gap |
| --- | --- | --- |
| E-01 | Native email and password sign-in. | Production identity and account recovery policy. |
| E-02 | Optional verified Magic Link and session revocation. | Delivery and enablement policy. |
| E-03 | Deferred. | Passkey scope and timing. |
| E-04 | Company service catalog, verified portal intake, protected photos and tenant inbox. | Pilot intake categories and fields. |
| E-05 | Customer request status, replies and history. ERP status and response synchronization is provisional. | Public status map and editorial rules. |
| E-06 | Synthetic live PDF access with ownership, role and category checks. | Production Relay and ERP document mappings. |
| E-07 | Company-controlled categories and roles for released ERP PDF information. | Partner fields and any non-PDF information model. |
| E-08 | Explicit tenant-scoped grants and a scoped primary contact. | Confirm contact and account cardinality. |
| E-09 | Invited additional contacts and revocable grants. | Company additional-contact policy. |
| E-10 | Optional primary-contact delegation. | Delegation scope and approval. |
| E-11 | Switching among explicitly granted tenants within the same company. | Multi-tenant rollout and identity ownership. |
| E-12 | Verified email, company approval and invitation for an existing synchronized contact. | Production review and matching policy. |
| E-13 | Optional verified prospect intake, own history, and controlled conversion or reconciliation. | Pilot admission and identity review policy. |
| H-01 | Tenant-specific name, copy, colors and logo. | Brand assets and copy approval. |
| H-02 | Tenant-specific configurable request topics. | Company catalog and publication process. |
| H-03 | Deferred. | ERP service-area sync and ownership rules. |
| H-04 | Tenant-admin visibility settings and enforced customer categories and roles. | Production data and role mapping. |
| H-05 | Scoped invitations from ERP and from authorized portal staff. | Mail delivery and invitation policy. |
| H-06 | Expiring signed, tenant-bound ERP admin launch. | Production signature and assurance contract. |
| H-07 | Scoped native workforce invitation path. | First-time native workforce MFA provisioning workflow. |
| H-08 | Configurable signed ERP launch can provision and update authorized workforce memberships. | Role mapping and lifecycle. |
| H-09 | Scoped administrator and service-staff roles. | Final role definitions and delegation. |
| H-10 | Tenant inbox with search, filtering, details, and protected attachments. | Operational triage policy. |
| H-11 | Customer conversation and ERP-visible authorized replies. | Responsibility for replies after ERP handoff. |
| H-12 | Portal review and supported transitions, with ERP status authority after acknowledgement. | Partner state and action map. |
| H-13 | Prospect review, acceptance, rejection and spam, controlled forwarding, and conversion approval. | Forwarding, review and retention policies. |
| B-01 | Scoped company creation, activation, suspension, installation enrollment and revocation. | Production platform operator responsibility. |
| B-02 | Platform administration view and synchronization status. | Operator workflow and privileges. |
| B-03 | Deferred. | Licensing API and activation rules. |
| S-01 | Scoped management API, revocable enrollment and audit. | Production management authentication and scope control. |
| S-02 | Installation registration with a one-time company-bound code and P-256 public key. | Partner key and installation ID lifecycle. |
| S-03 | Short-lived scoped ERP tokens, replay protection and live authorization checks. | Production token claims and signing agreement. |
| S-04 | Idempotent ERP tenant provisioning and scoped branding management. | Production tenant references and field ownership. |
| S-05 | Versioned customer and contact synchronization, replays and deactivation. Prospect conversion consumes synchronized records. | ERP field mappings and source revision semantics. |
| S-06 | Leased request delivery, acknowledgement, status updates, replies and prospect conversion acknowledgement. | Import deduplication and operational workflow. |
| S-07 | Synthetic Relay contract and guarded read-only live access. | Production endpoints, per-tenant token binding and authorization. |
