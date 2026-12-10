# Security and privacy operating boundaries

Use the [target architecture](TARGET_ARCHITECTURE.md) and [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) for implemented scope and verification. This document describes the operating boundaries for an authorized company; it is not legal advice or a certification.

## Access and files

- Company and technician users operate on their own active tenant through the workforce session. Customer access uses a separate principal and exact request recipient binding. Platform operators configure tenants under independent privileges and MFA, without general business-record access.
- PostgreSQL transaction-local tenant context, composite foreign keys, FORCE RLS and separately provisioned runtime, worker and operator roles underpin server-side isolation. Feature restrictions never grant otherwise missing resource privileges.
- Use approved OIDC identity settings and assurance claims for production. Recovery must verify the account holder and invalidate existing sessions. Keep provider credentials, signing keys, backup keys and Data Protection data out of source, logs and support tickets.
- File objects remain private. Uploads require validation and an authorized scan result before access; download checks include recipient, version and checksum. Internal evidence remains separate from a customer-safe published copy.
- Keep session, origin, CSRF, rate-limit and security-header controls enabled. Review dependency and application changes through the existing CI and independent release approval process.

## Data subject rights

The signed-in linked customer can export their own request data and correct name or phone on an early-stage request. The audit records the correction but not replacement contact values. Account credentials and verified email follow independent identity procedures. For additional access, correction, erasure or restriction of a linked request, the privacy case register records a submission and the company administrator's review status. Hold, resume and closure require an internal decision reference, and closure is disallowed while a case is held. The case record never authorizes or executes a business-record mutation or deletion, and does not determine legal grounds. The actual decision and retention/erasure procedure remain controller-reviewed. Do not imply that export includes every data category or that submitting a case authorizes erasure.

Before commercial activation, the data controller must approve the lawful retention rules for each data category, treatment of immutable inspection and invoice originals, account correction/recovery responsibilities, legal-hold criteria and the disposal process. No statutory term is inferred here. Verify synthetic deletion/retention operations and restore behavior before authorized execution; record accountable operator, purpose, scope and outcome. Preserve data under hold and required history. Never use fixture cleanup to remove business data.

## Incident and support

Keep external delivery held in demo. If access, integrity or scanner status is uncertain, fail closed for affected records and preserve audit evidence. Escalate to the authorized operations owner. Follow [deployment and recovery operations](../ops/README.md) to verify current images, readiness, backup and rollback. Communicate via the controller's approved incident process after independent assessment. Do not claim GDPR, VDE or electronic-signature certification without appropriate approval.
