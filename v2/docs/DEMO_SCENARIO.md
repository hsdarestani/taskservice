# TaskService synthetic demonstration

Use the [company-specific synthetic demo](https://taskservice.smarbiz.sbs/unternehmen/demo) for branded service discovery and authorized fixture accounts. The product website at the canonical root presents a separate demo chooser with role-specific entry points after the product-site release is verified. The demo holds external mail. Use the enabled disposable fixture for the inspection portion. The [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) identifies which revision and environment verified each path.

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

Publisher runs a single-request acceptance journey against the hosted isolated tenant with application-native sessions. The [V2 validation workflow](../../.github/workflows/taskservice-v2.yml) exercises the joined browser journey through all four portals on disposable PostgreSQL and publishes the 390, 768, 1024 and 1440 px Chromium review artifacts. The [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) records the exact runs and physical-device and delivery gaps. Use synthetic records throughout.
