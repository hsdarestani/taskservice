# TaskService company administrator guide

Open the Company workspace (*Unternehmenspanel*) through your company's service portal. Use an authorized workforce account. Company administration, dispatch, review and publication are separate grants; a platform configuration account does not grant access to operating records.

## Set up the daily operation

1. Under **Team and permissions** (*Team und Rechte*) invite approved staff and review their active memberships, roles and grants. Assign the appropriate branch and ask the platform operator to review the effective constraints if a feature is unavailable.
2. Under **Dispatch** (*Disposition*) configure repeating work windows, absences and booking enforcement for each technician. Check proposed slots before assignment and confirm that times are interpreted in Europe/Berlin.
3. Use **Service requests** and the overview queue shortcuts or queue selector to triage, prioritize and assign a request. Priority labels and row markings distinguish urgent and high-priority requests. Customers can confirm a booked window. Moving an appointment can require reconfirmation; never assume a previously confirmed slot still applies.
4. Open **Customers and assets** to maintain operational equipment, registrations and inspection planning where enabled. Check the qualification and instrument records before allocating inspection work.

## Review and publish work

Review internal evidence and the submitted work report or inspection as an independent authorized reviewer. For an inspection, record findings, corrective work and any reinspection deadline. Do not publish internal evidence as customer evidence merely because the scan succeeded. Publish only the approved rendition using the publication queue. The customer accesses only authorized document versions, and the original invoice comes from the approved accounting source. Complete the request after required evidence and publication steps are satisfied.

## Communicate and recover delivery

Use the request conversation for customer-facing messages and **Company chat** for eligible workforce collaboration. In the integration and team views, authorized administrators can review failed external deliveries. Acknowledge reviewed failures and replay only when permitted by the environment and approved destination. The public demo holds external delivery; do not enter real addresses or customer data.

See [Integration API](INTEGRATION_API.md) for connection mapping and reconciliation. Data ownership remains explicit, and a signed receipt does not change request state. Commercial integration activation requires an approved connection and recipient.

Under **Team and permissions**, the company administrator can open **Privacy requests**. Start review of an incoming case, place it on hold or resume it, and record a documented decision reference before closure. A held case cannot close until resumed. The register does not execute erasure, alter documents or determine retention periods. Apply the controller's approved procedures outside this non-destructive status workflow, and record the reference without entering personal data. Closed cases remain selectable for review.

## Prepare a company handover

While the company is active, ask the platform operator to enable **Handover inventory** (*Übergabeverzeichnis*) for the authorized company-wide administrator. Open **Team and permissions** and download the audited inventory. Verify the company slug, revision, catalog, branches and request references against the approved destination. Use the agreed records process to transfer protected documents and contact data. Confirm receipt and an authorized recovery checkpoint before suspension or deactivation.

## Escalate

Report permission, availability or scanning errors to the authorized operator. Include the time, workflow and synthetic reference rather than private payloads or credentials. Follow [operations](../ops/README.md) for a release incident and the [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) for open field validation. Agree retention, offboarding and data handover policies before commercial use.
