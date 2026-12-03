# TaskService synthetic demonstration

Use the [public synthetic demo](https://taskservice.smarbiz.sbs) for the branded portal, workspace navigation and authorized fixture accounts. The demo holds external mail. Use the enabled disposable fixture for the inspection portion. The [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) identifies which revision and environment verified each path.

| Step | Persona and action | Observable result |
| --- | --- | --- |
| 1 | Platform operator checks the configured company, catalog and effective feature policies | Role-specific platform dashboard, audit record and scoped controls |
| 2 | Customer selects an electrical service, fills the request and opens it after verified association | Customer timeline, customer-only access and visible confirmation |
| 3 | Company dispatches the request and proposes an appointment | Assigned technician and a confirmed window scoped to the customer |
| 4 | Technician reports travel or arrival, then records time, work, materials and results | Customer sees approved arrival updates. Company receives the work report for review. |
| 5 | In the enabled disposable fixture, staff link an asset passport, record a calibrated instrument and qualification, submit a failed inspection, document corrective work and close a clean reinspection | Independent confirmation, immutable archived versions, overdue and closed planning states |
| 6 | Designated publisher checks and publishes the customer-safe protocol or work report | Linked customer downloads the exact approved copy. An unrelated customer cannot retrieve it. |
| 7 | Publisher replaces or withdraws the protocol | Only the currently published copy is available from the portal |
| 8 | Customer changes the document email preference and reads ticket messages after a simulated connection interruption | Preference persists, outbound mail stays held, and the conversation catches up in order |

The automation uses disposable PostgreSQL, Chromium and application-native synthetic sessions for inspection, notification preferences and chat recovery. The [V2 validation workflow](../../.github/workflows/taskservice-v2.yml) defines the required test commands and publishes the screenshots. Keep demonstration records fictitious. Use a configured local environment with inspection enabled for the full technical evidence flow.
