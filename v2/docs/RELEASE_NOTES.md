# Release notes

## V4.0 preparation

- On 8 December 2026, [Publisher 48018694428](https://github.com/hsdarestani/publisher/actions/runs/48018694428) deployed `084ee85aaaf37a9461161793839f70975c40ee9b` from [TaskService PR #56](https://github.com/hsdarestani/taskservice/pull/56) to the existing synthetic demo. All 64 tests passed before cutover. The release verified backup and restore, exact API and worker images, live assets and service worker, responsive public pages, and the isolated native-session service and inspection journey. See the [release status](V4_RELEASE_STATUS.md) and [demo scenario](DEMO_SCENARIO.md) for the presentation evidence and remaining live browser rehearsal.
- The canonical product website now explains the complete electrical-service journey, with four authentic synthetic application views, separate demo entry points, German and English, and a distinct tenant-branded public portal. Installed application and notification entry remain under `/service`; verified tenant aliases still resolve directly to their own customer home. See the [product presentation and visual acceptance](V4_PRODUCT_PRESENTATION.md) for the visual source and evidence boundaries.
- The recovered synthetic demo verified signed outbound recovery in held mode, request mapping access with no live connection configured, and early contact correction for linked customers. It also exercised the privacy case review, hold and closure workflow. Company review records the decision reference and preserves the business records. See the [complete hosted cutover](https://github.com/hsdarestani/publisher/actions/runs/47688403945).
- The keyboard skip link focuses the main content without changing the selected company or workforce section. The following [hosted release](https://github.com/hsdarestani/publisher/actions/runs/47688937082) verified the public paths and the enhanced restore checks for integration mappings and privacy cases.
- Dedicated [Company administrator](COMPANY_ADMIN_GUIDE.md) and [Technician](TECHNICIAN_GUIDE.md) guides complement the customer and platform guides. External SCC access, real DNS/TLS, field equipment protocol acceptance, production identity, approved delivery and independent off-host recovery remain distinct gates.
- The [release evidence checkpoint](V4_RELEASE_STATUS.md) documents the latest verified infrastructure measurements, unresolved approvals and known limitations. See [visual QA](V4_VISUAL_QA.md), [security and privacy](SECURITY_PRIVACY.md) and the [release and recovery runbook](RELEASE_RECOVERY_RUNBOOK.md).
- The Company workspace offers audited internal priorities and a queue for open priority jobs. The hosted synthetic journey covers assignment, confirmation, reschedule, technician arrival, evidence scans, independent review and customer access to published documents.
- Dispatch can check the assigned technician’s calendar from the appointment form. During the job, technicians can upload private work photos for the assigned team. The scanner must approve the photo before download.
- The hosted company exercise verifies catalog visibility, required intake answers, suspension and reactivation with retained data and audit.
- The standard release preflight identifies the specific host-memory, TaskService service group or disk threshold that blocked a release. The [operations guide](../ops/README.md#production-capacity-preflight) records the measurements and remediation options.

## V3.2 inspection and protocol acceptance

- The inspection path links an asset passport, documents technician and reviewer authorization, records measurements and calibration evidence, and archives a versioned PDF.
- The synthetic native-session acceptance covers failed results, corrective work, clean reinspection, customer-safe publication, replacement and revocation. The PDF fixture checks all pages, checksums and redaction.
- Standards-specific protocols, legally qualified signatures and external acceptance require specialist validation. Hosted testing enables inspections in a dedicated synthetic tenant.

## V3.3 communication and notification increments

- Request conversations show recent messages, offer older history and catch up after a connection outage. The browser test exercises initial connection failure, backfill, account permissions and recovery.
- Document email preferences apply to inspection protocols, work reports and invoices. Notifications are generic, and the worker verifies the current recipient binding and publication state before attempting delivery.
- A versioned Web Push receiver opens the authenticated portal with a generic notification. Controlled-provider tests cover account-bound registration, logout, unsubscribe and retry. The synthetic demo holds external delivery.

## V3.4 first responsive and accessibility pass

- The four workspaces and authorized request tabs are tested at 390, 768, 1024 and 1440 CSS pixels. Coverage includes keyboard focus, language, light/dark/system appearance and selected contrast checks.
- Tablet workspace navigation and the customer notification control were refined. Chromium screenshots and the remaining physical-device and accessibility gates are tracked in the [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md).
