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

Draft classification records the partner sketch's maturity. Release status describes this synthetic release candidate. Any partner-dependent feature remains subject to rollout approval.

| ID | Draft classification | Release status | Coverage | Open decision or gap |
| --- | --- | --- | --- | --- |
| E-01 | Proposed | Implemented but awaiting partner approval | Native email and password sign-in. | Production identity and account recovery policy. |
| E-02 | Proposed | Implemented but awaiting partner approval | Optional verified Magic Link and session revocation. | Delivery and enablement policy. |
| E-03 | Open | Deferred | Deferred. | Passkey scope and timing. |
| E-04 | Confirmed | Implemented and verified | Company service catalog, verified portal intake, protected photos and tenant inbox. | Pilot intake categories and fields. |
| E-05 | Open | Implemented but awaiting partner approval | Customer request status, replies and history. ERP status and response synchronization is provisional. | Public status map and editorial rules. |
| E-06 | Exploratory | Implemented but awaiting partner approval | Synthetic live PDF access with ownership, role and category checks. | Production Relay and ERP document mappings. |
| E-07 | Open | Partially implemented | Company-controlled categories and roles for released ERP PDF information. | Partner fields and any non-PDF information model. |
| E-08 | Proposed | Implemented but awaiting partner approval | Explicit tenant-scoped grants and a scoped primary contact. | Confirm contact and account cardinality. |
| E-09 | Proposed | Implemented but awaiting partner approval | Invited additional contacts and revocable grants. | Company additional-contact policy. |
| E-10 | Proposed | Implemented but awaiting partner approval | Optional primary-contact delegation. | Delegation scope and approval. |
| E-11 | Open | Implemented but awaiting partner approval | Switching among explicitly granted tenants within the same company. | Multi-tenant rollout and identity ownership. |
| E-12 | Proposed | Implemented but awaiting partner approval | Verified email, company approval and invitation for an existing synchronized contact. | Production review and matching policy. |
| E-13 | Proposed | Implemented but awaiting partner approval | Optional verified prospect intake, own history, and controlled conversion or reconciliation. | Pilot admission and identity review policy. |
| H-01 | Confirmed | Implemented and verified | Tenant-specific name, copy, colors and logo. | Brand assets and copy approval. |
| H-02 | Confirmed | Implemented and verified | Tenant-specific configurable request topics. | Company catalog and publication process. |
| H-03 | Open | Deferred | Deferred. | ERP service-area sync and ownership rules. |
| H-04 | Open | Implemented but awaiting partner approval | Tenant-admin visibility settings and enforced customer categories and roles. | Production data and role mapping. |
| H-05 | Open | Implemented but awaiting partner approval | Scoped invitations from ERP and from authorized portal staff. | Mail delivery and invitation policy. |
| H-06 | Open | Implemented but awaiting partner approval | Expiring signed, tenant-bound ERP admin launch. | Production signature and assurance contract. |
| H-07 | Open | Partially implemented | Scoped native workforce invitation path. | First-time native workforce MFA provisioning workflow. |
| H-08 | Open | Implemented but awaiting partner approval | Configurable signed ERP launch can provision and update authorized workforce memberships. | Role mapping and lifecycle. |
| H-09 | Open | Implemented but awaiting partner approval | Scoped administrator and service-staff roles. | Final role definitions and delegation. |
| H-10 | Open | Implemented and verified | Tenant inbox with search, filtering, details, and protected attachments. | Operational triage policy. |
| H-11 | Open | Implemented but awaiting partner approval | Customer conversation and ERP-visible authorized replies. | Responsibility for replies after ERP handoff. |
| H-12 | Open | Partially implemented | Portal review and supported transitions, with ERP status authority after acknowledgement. | Partner state and action map. |
| H-13 | Open | Implemented but awaiting partner approval | Prospect review, acceptance, rejection and spam, controlled forwarding, and conversion approval. | Forwarding, review and retention policies. |
| B-01 | Confirmed | Implemented but awaiting partner approval | Scoped company creation, activation, suspension, installation enrollment and revocation. | Production platform operator responsibility. |
| B-02 | Open | Implemented and verified | Platform administration view and synchronization status. | Operator workflow and privileges. |
| B-03 | Open | Deferred | Deferred. | Licensing API and activation rules. |
| S-01 | Exploratory | Implemented but awaiting partner approval | Scoped management API, revocable enrollment and audit. | Production management authentication and scope control. |
| S-02 | Exploratory | Implemented but awaiting partner approval | Installation registration with a one-time company-bound code and P-256 public key. | Partner key and installation ID lifecycle. |
| S-03 | Exploratory | Implemented but awaiting partner approval | Short-lived scoped ERP tokens, replay protection and live authorization checks. | Production token claims and signing agreement. |
| S-04 | Exploratory | Implemented but awaiting partner approval | Idempotent ERP tenant provisioning and scoped branding management. | Production tenant references and field ownership. |
| S-05 | Exploratory | Implemented but awaiting partner approval | Versioned customer and contact synchronization, replays and deactivation. Prospect conversion consumes synchronized records. | ERP field mappings and source revision semantics. |
| S-06 | Exploratory | Implemented but awaiting partner approval | Leased request delivery, acknowledgement, status updates, replies and prospect conversion acknowledgement. | Import deduplication and operational workflow. |
| S-07 | Exploratory | Implemented but awaiting partner approval | Synthetic Relay contract and guarded read-only live access. | Production endpoints, per-tenant token binding and authorization. |

## Partner decisions F-01–F-08

| ID | Release behavior | Remaining decision |
| --- | --- | --- |
| F-01 | Customer and contact records synchronize. Documents are read live. | Approve the authoritative field list and live-versus-synchronized data classes. |
| F-02 | Explicit tenant grants allow switching within a company. | Confirm identity resolution, rollout scope and ownership across ERP tenants. |
| F-03 | Acknowledged request delivery supports revisioned ERP status and reply exchange. | Approve the status map and authoritative response behavior. |
| F-04 | ERP ingress 1.4 and Relay 1.0 are versioned provisional contracts. | Agree supported partner versions, upgrade windows and compatibility policy. |
| F-05 | Portal grants and synthetic ERP ACL checks both apply to documents. | Agree responsibility, role and contact mappings, and evidence for the real ERP checks. |
| F-06 | Native sessions, scoped invitations, signed ERP staff launch, verified self-registration and prospect approval are available. | Approve allowed onboarding paths, delegated authority and staff MFA provisioning. |
| F-07 | The platform supports tenant branding and domain verification. The synthetic fixture holds outbound email. | Confirm domain ownership, addresses, real mail provider and deliverability policy. |
| F-08 | The validated candidate contains the implemented Stage 1–3 portal workflows. | Agree initial pilot scope, launch criteria, review and forwarding defaults, and retention. |

## ZIEMER dependencies Z-01–Z-05

| ID | Dependency |
| --- | --- |
| Z-01 | Confirm the production operator, hosting and support responsibilities, data tenancy, and operating agreements. |
| Z-02 | Approve token claims, audiences, key binding, signing and revocation for ERP and Relay. |
| Z-03 | Approve the production Management API authorization, operator scopes and credential lifecycle. |
| Z-04 | Supply the production ERP structure, Relay routes, and customer, contact, document and status mappings. |
| Z-05 | Validate the company requirements for branding, catalog, access roles, and the prospect and retention pilot. |
