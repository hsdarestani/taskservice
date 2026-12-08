# TaskService synthetic demonstration

Start at the [product website](https://taskservice.smarbiz.sbs/) and open the [company-specific synthetic demo](https://taskservice.smarbiz.sbs/unternehmen/qa-inspection-4e044cc42c) for branded service discovery. [Publisher 48018694428](https://github.com/hsdarestani/publisher/actions/runs/48018694428) verified the deployed revision, the public role links and the isolated native-session journey. External mail and Push remain held. Use the active ZIEMER presentation tenant for the walkthrough. The [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) records the evidence for each path.

[Publisher 48119324817](https://github.com/hsdarestani/publisher/actions/runs/48119324817) prepared the active **Elektroservice Rhein-Main · ZIEMER-DEMO** tenant and verified four role sessions through the host-side application interface. The completed reference case **Wiederkehrende Prüfung der Unterverteilung EG · DEMO** has customer PDF version 5 and a customer message. The separate case **Störung der Flurbeleuchtung · DEMO** is scheduled with an assigned technician. The timed browser rehearsal and signed-in captures are still pending.

Prepare these four browser profiles before the walkthrough. The public tenant page is the entry for service discovery. The customer account is the authenticated workspace for appointments and documents.

| Profile | Demo entry | First verified screen |
| --- | --- | --- |
| Platform operator | [/plattform](https://taskservice.smarbiz.sbs/plattform) | Platform overview after MFA |
| Company administrator | [/unternehmen/qa-inspection-4e044cc42c/betrieb](https://taskservice.smarbiz.sbs/unternehmen/qa-inspection-4e044cc42c/betrieb) | Service overview and queues |
| Technician | [/unternehmen/qa-inspection-4e044cc42c/technik](https://taskservice.smarbiz.sbs/unternehmen/qa-inspection-4e044cc42c/technik) | Assigned visits and daily schedule |
| Customer | [/unternehmen/qa-inspection-4e044cc42c/konto](https://taskservice.smarbiz.sbs/unternehmen/qa-inspection-4e044cc42c/konto) | Customer's own requests |

For steps that change records, create a new fictional request within the approved presentation tenant. Keep the same request reference from intake through download. Preserve the completed reference case for a clearly announced fallback. Prepare the equipment, instrument and qualified reviewer in advance. Use separate authorized sessions for submission, independent review and publication.

Use the existing private operating channel to obtain authorized demo credentials. The platform account uses its enrolled authenticator. The [verified recovery run](https://github.com/hsdarestani/publisher/actions/runs/48106753185) checked sign-in after the password rotation. Prepare a fresh approved rehearsal fixture before the meeting and retain its reference in the presenter notes. Acceptance fixtures are retired after the run.

| Step | Persona and action | Observable result |
| --- | --- | --- |
| 1 | Platform operator provisions a synthetic electrical service company and reviews its branding, catalog and effective feature policies | Role-specific platform dashboard, audit record and scoped controls |
| 2 | Customer selects an electrical service, fills the request and attaches a synthetic photo | Customer timeline, customer-only access and scanned intake evidence |
| 3 | Company sets Berlin working hours and an absence, checks proposed times, sets the internal priority and assigns the technician with an available appointment | The calendar explains conflicts. A rejected slot preserves the request. The work queue reflects the priority and the customer sees the booked window. |
| 4 | Customer confirms the window. Company reschedules it, then the customer confirms the replacement. Technician reports arrival, starts work and uploads a synthetic work photo | The prior confirmation clears. The customer sees arrival and the assigned team can open the scanned work photo. |
| 5 | In the enabled disposable fixture, staff link an asset passport, record a calibrated instrument and qualification, submit a failed inspection, document corrective work and close a clean reinspection | Independent confirmation, immutable archived versions, overdue and closed planning states |
| 6 | Technician submits time, work, materials and results. An independent reviewer approves the report and the invoice original | The approved report appears in the publication queue after its PDF is ready. The invoice original appears after scanning and approval. |
| 7 | Designated publisher publishes the customer-safe inspection protocol, report and invoice. Company marks the job complete after report publication | The linked customer downloads the permitted documents. Earlier versions and unrelated accounts remain denied. |
| 8 | Exchange a synthetic ticket message and show the customer's notification preference | The message persists. The demo holds external delivery. |
| 9 | Review platform audit, request history and a denied cross-tenant read. Retire the isolated demonstration tenant | Audit shows the recorded actions and the retired tenant no longer serves the request. |

Publisher runs a single-request acceptance journey against the hosted isolated tenant with application-native sessions. The [V2 validation workflow](../../.github/workflows/taskservice-v2.yml) exercises the joined browser journey through all four portals on disposable PostgreSQL. Record the deployed revision, request reference, role, action and observed result for each live browser step. Capture presentation views with synthetic records only. The [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) records the exact runs and physical-device and delivery gaps.
