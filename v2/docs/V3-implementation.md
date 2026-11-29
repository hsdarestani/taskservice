# TaskService V3 implementation tracker

[PR #5](https://github.com/hsdarestani/taskservice/pull/5) targets `codex/taskservice-v2-core`.

## Release candidate

| Capability | Backend and persistence | Frontend | Feature and permission checks | Languages | Verification | Deployment and limits |
| --- | --- | --- | --- | --- | --- | --- |
| Platform account MFA | Native platform operators require TOTP even with demo password-only mode enabled. Existing password-only sessions fail the operator check. External identity continues using configured assurance. | Existing workforce login and dedicated platform workspace | Platform owner only, independent of configurable business features | German | Native TOTP, replay, revocation, workforce and tenant denial tests | PR only. Production identity-provider verification pending |
| Feature registry and shutdown | Registered keys, parent dependency, platform exclusions, company overrides and policy history stored in PostgreSQL | Searchable company controls, platform filter, bulk selection, save and history | Server resolver applies global exclusion, plan exclusion, company override, then default. A disabled parent closes intake for its services. Owner controls require assurance, CSRF, expected revision and idempotency key. | German UI, English labels on registry definitions | Owner, ordinary admin, guest, stale write, replay and hierarchy tests | PR only. Branch, role and user overrides, scheduling, rollout percentages, usage and existing-module integration remain open |
| Commercial entitlements | Per-company plan and a separate persisted list of exclusions per plan | Essential, Professional, Enterprise and custom plan selection | Platform owner can set limits on feature availability. A commercial grant cannot grant an identity permission. | German | Plan exclusion survives company enable and global changes | PR only. All four plans inherit the same baseline until configured. Metering, billing, seats and per-customer license terms remain open |
| Electrical catalog | 18 stable service IDs. Four default offerings. Legacy category labels remain readable. | Company-specific catalog, search, request wizard and request detail | Every service depends on intake. New submissions recheck eligibility inside the write transaction. Completed request retries replay the original result. | German UI, English registry labels | Direct API, guest browser submission, historical-category migration and multiple tenants | PR only. Installation, fault diagnosis, inspection and lighting are default-on. Confirm the first customer's actual offerings before release. Emergency and other specialist offerings are opt-in |
| Per-service forms | Each tenant can configure instructions, zero to three required photos and up to eight text or yes/no fields. Fields can depend on an earlier affirmative answer. The API validates the template version, fields and actual photo count, then records question labels with answers. | Platform company editor, customer wizard and authorized request detail | Scoped by company and registered service. Ineligible catalog entries stay unavailable. Historical answers remain on the original request. | German UI, tenant-authored labels | Server validation, photo threshold, stale template, hidden answer rejection, historical persistence, browser editing and required-field behavior | PR only. Qualification, pricing, duration, material and inspection rules remain open |
| Dispatch calendar | Paginated interval-overlap query with Europe/Berlin day, week and month boundaries. Uses current assignment and excludes cancelled appointments. | Company dispatch agenda and technician calendar link to the actionable request | Calendar feature enforced in API and workspace navigation. Company and dispatcher see their tenant. Technicians see their assigned work. | German | Tests span midnight, roles, foreign tenant, disabled feature and calendar modes. Browser opens an actual scheduled job. | PR only. Drag-and-drop, staff availability, recurrence, maps and qualification-based assignment remain open |
| Schema upgrade and downgrade | Migrations 010 and 011 are additive except for widening the allowed category identifiers. Downgrade checks protect configured policy, forms, recorded answers and new categories. | Existing requests retain their labels and details | Dedicated database roles and scoped request reads | Independent of locale | Disposable PostgreSQL upgrade/downgrade and historical category checks | Production backup, restore rehearsal and resource checks required |

## Existing workflows and remaining development

The V2 traceability document records inherited implementations and the checks behind them. Historical deployment statements there describe earlier releases. [V2 evidence](V2-traceability.md)

| Work package | Existing behavior | Remaining acceptance work |
| --- | --- | --- |
| Operations and CRM | Requests, ownership claims, assignment, status transitions, appointments, request messages and reports | Customer organization and contact records, inquiry conversion, orders, projects, recurring scheduling, subcontractors, SLAs, task lists, quality, complaints, defects and warranty |
| Buildings and assets | Requests can carry photographs | Customer locations, floors and rooms, installation register, QR lookup, digital equipment passports, technical documents, warranties, condition history and maintenance contracts |
| Electrical inspections | Staff can submit and review versioned work reports and generate PDFs. Inspection services can be requested. | Inspection protocol editor, instrument and unit tracking, measurements, defect classification, signatures, corrective action, reinspection and qualified review |
| Workforce | Tenant-scoped memberships, invitations and technician assignments | Branches, custom roles, skills, certificates, shifts, absence, travel, time, breaks, overtime, training and workload |
| Inventory and fleet | Work reports can record materials | Inventory ledger, suppliers, purchasing, reservations, transfers, vehicle stores, scanning, reorder thresholds, fleet assignments, service and mileage |
| Finance | Invoice upload, quarantine, review and release to authorized customers | Quotations and acceptance, prices, taxes, invoices and credit notes, payments, reminders, profitability, exports and structured invoice validation |
| Customer portal and documents | Request intake, confirmation, messages, versioned reports and invoice downloads | Self-service booking and rescheduling, quotation approval, equipment, contracts, feedback, general document library, metadata, previews and permission-aware document search |
| Mobile and offline | Technician views, daily calendar, reporting and public offline fallback | Protected offline drafts, retry queues, conflict resolution, QR/barcode capture, voice notes, field signatures and physical-device acceptance |
| Search, design and localization | Catalog search, request title search, role-specific navigation and shared blue/navy styling | Cross-module authorized search, indexed German matching, keyboard palette, saved queries, whole-product English localization, dark theme and full accessibility review |
| Workflow, AI and analytics | Explicit lifecycle transitions, mail/report/scan queues, signed integration inbox, selected operational counts | Workflow authoring, triggers, approvals, retry governance, provider configuration, AI quotas/costs, financial and workforce analytics and drill-down |
| Platform, privacy and operations | Dedicated operator interface, company lifecycle, branding, audit, tenant isolation, readiness, backup and recovery utilities | Time-limited audited support, branch lifecycle, custom domains, storage quotas, operational dashboards, privacy requests, retention enforcement, external services and verified production recovery |

Unimplemented work packages have no V3 backend, UI, feature registration, locale acceptance, automated acceptance or production release recorded. Inherited components require integration and verification under V3 before the corresponding work package can be closed.

## German inspection and invoicing boundaries

For the work-equipment inspections within §14 BetrSichV, the record must capture the inspection type, scope, outcome and qualified signatory. The retention requirement extends at least to the next inspection. Qualifying electronic transmission requires an electronic signature. Map the applicable inspection regime and qualified person's review before releasing a protocol. [BetrSichV §14(7)](https://www.gesetze-im-internet.de/betrsichv_2015/__14.html) · [DGUV guidance on recurring inspections](https://publikationen.dguv.de/widgets/pdf/download/article/2879)

The German Finance Ministry identifies XRechnung and eligible ZUGFeRD profiles as structured invoice formats. A PDF or XML upload passing the scanner establishes file handling only. Financial release work still needs format/profile validation, retention of the structured original, auditable review and professional verification of scope and transition dates for each company. [BMF e-invoicing FAQ](https://www.bundesfinanzministerium.de/Content/DE/FAQ/e-rechnung.html)

### Workforce search and dispatch

Workforce search adds a tenant-scoped search endpoint, a platform/plan/company feature switch and a keyboard-accessible search dialog. Administrators and dispatchers can find requests and active technicians. Technicians can find their assigned requests. The endpoint limits each result group to 12 and supports German transliteration. Document, asset, and platform-wide search remain open.

The integration inbox now respects global, plan and company settings at the webhook, admin API and navigation. Pausing intake preserves stored events and idempotent acknowledgements for previously accepted deliveries. New deliveries resume after re-enablement.

The dispatch week view now accepts drag-and-drop between dates and provides a keyboard/touch rescheduling form. Both routes use the existing revision, role, conflict and notification rules. A move preserves the technician, elapsed duration and customer note. Dispatchers review the Berlin start time before saving, including ambiguous clock changes. Staff availability and qualification matching remain open.

Staff assignment uses a searchable, keyboard-operable combobox. The submitted value is the selected technician ID. Typing a different name clears the previous ID. Free text cannot be submitted as a selection. Other entity pickers still require rollout.

Local verification of search, integration control, technician selection and calendar moves passed 29 PostgreSQL/backend/integration tests and four frontend access tests. Playwright dragged a scheduled job to a different day and verified the submitted move, selected a technician by keyboard, searched at 390 and 1366 px, and followed the result into the directory.

### Customer, building and electrical asset register

Migration 012 adds a tenant-isolated hierarchy of customer records, buildings and assets. The opt-in register has create, edit, navigation, paginated lists, search and German/English record forms. A stable equipment-passport URL and locally generated downloadable QR code open the same access-controlled record. Administrators can maintain records and dispatchers can read them. Changing a label preserves the asset URL. Concurrent edits use record revisions and creation retries use idempotency keys. No destructive record operation is exposed. Platform, plan and tenant settings control both the register and its entries in workforce search. Inspections, CRM contact roles, document histories and customer-facing equipment access remain open.

Local acceptance passed 30 backend/integration tests and four frontend access tests. Browser coverage includes creating a customer, building and asset, opening the QR passport at 390 px, revisiting its protected URL, and navigating back to the building. The register remains opt-in.

The workforce and platform navigation, workforce search, asset register and dispatch calendar share a persistent German/English language preference. The calendar keeps Berlin wall-time semantics in both languages. Browser coverage includes switching the mobile register and calendar to English. Other workspaces, forms and API validation messages still require translation.

Dispatchers can now check which active technicians have a conflicting booking in a proposed Berlin time window. The query handles adjacent bookings, overnight appointments and repeated hours. It is tenant-scoped, paginated and subject to the calendar feature switch. The result describes bookings. Working shifts, leave and qualification records are still separate requirements.

Availability and shared locale verification passed 30 PostgreSQL/backend/integration tests and four frontend access tests. The Chromium workflow verified an occupied technician after a drag-and-drop reschedule, checked the mobile English calendar and followed a protected passport link.

## Release status · 2026-11-29

Application revision `20e2ce696ae1be7c6ddb7987604514c1883ed7a4` passed [CI](https://github.com/hsdarestani/taskservice/actions/runs/46191887698). PR #5 remains open. Production deployment, migrations 010–012, API and Worker revision verification, demo activation and live role acceptance are pending. A recovery rehearsal passed. The next action is to verify the remaining readiness and demo eligibility requirements before release. Additional product work remains deferred.


## V3.1 — stabilization and control improvements

The V3 demo application revision 20e2ce6 was deployed successfully, including migrations, encrypted host-local recovery rehearsal and matching API/worker images. Public browser smoke checks passed. Optional feature activation and complete live role acceptance remain to be verified. Production customers require independent off-host recovery and sufficient measured capacity.

### First increment — company controls and workspace search

This branch implements owner-only atomic bulk company feature overrides, retaining global/plan exclusions, parent dependencies, revision guards, idempotency and per-feature audit records. The company feature list supports filtered bulk operations with confirmation and searches German labels, English labels and stable keys. Platform policy search uses the same fields. Workspace search includes request descriptions, category identifiers, exact request UUIDs and visible register details; contact names and telephone numbers are searchable only by company staff, not technicians. Existing tenant and assignment restrictions remain enforced. Automated integration tests are added; CI and live acceptance are pending.

The first increment now also registers default-on report and invoice processing controls. A disabled control suppresses new submissions, uploads, review and publication operations at the API as well as the UI; authorized document retrieval, existing accepted idempotent retries, revocation, and queued security processing remain available. This deliberately pauses processing rather than removing access to retained business records. Existing completion prerequisites are not bypassed. Integration tests cover pause, replay, download and revocation. The feature registry now contains 25 entries (18 electrical services and seven business controls).

### Remaining V3.1 acceptance

- Verify each demo role and enabled module in the deployed environment.
- Extend feature control to inherited business modules with backend enforcement, and design branch, role and user scopes without granting identity permissions.
- Finish shared searchable pickers, cross-module search and pagination, accessible consistent forms, locale coverage, responsive layouts, dark mode and motion respecting reduced-motion preferences.
- Record verified releases and operational capacity; do not enable unfinished modules.

V3.2 electrical inspections, measurements, instruments, qualified review, defects, reinspection and validated report generation follow this foundation. Later work packages remain as listed above.


### Second increment — role and individual workforce feature restrictions

Migration 013 adds independent company-owned restriction records (a bounded array of stable scope/key identifiers). The owner can restrict six workforce features — dispatch calendar, asset register, workspace search, integration inbox administration, report processing and invoice processing — for an entire staff role or an individual active tenant member. Removing an individual restriction never grants identity permissions or overrides a role, company, plan or global exclusion. Public service catalog and machine webhook policy remain company-level. The owner-only staff lookup exposes only a bounded directory of IDs, names and roles, not login subjects or credentials. Existing revision checks, idempotency, MFA and platform audit apply. UI and server entry points use the scoped resolver; retained documents and authorized revocation stay available. Integration tests for invalid targets, owner access, replay, role precedence and navigation have been added; the latest CI and deployment are pending.

Branch lifecycle and assignment, branch-level feature policy, customer-level policy and wider module coverage are not implemented by this increment. Rollback of migration 013 refuses to erase configured restrictions.


### Third increment — branches and workforce assignment

The role/member increment at b3622dc passed all 32 backend/integration and four frontend access tests and the CI image build ([CI](https://github.com/hsdarestani/taskservice/actions/runs/46259584960)). Migration 014 adds relational tenant-isolated branches and single-branch staff assignments, composite foreign keys and RLS. The platform owner can create, rename, archive and reactivate branches and assign or unassign staff. Archiving requires zero assignments; inactive assigned staff remain discoverable for cleanup. Duplicate branch names and cross-tenant targets are rejected. Existing company revision, idempotency and audit protections apply.

The six workforce feature restrictions also support branch scope. Actor resolution obtains the current branch from the persisted assignment, never from a request parameter. A branch denial cannot be bypassed by removing a role or member restriction. The platform UI adds branch lifecycle, bounded staff search and assignment, and branch selection in the scoped restriction editor. Branch support is deliberately for commercial feature restrictions, not branch-level ownership of work orders, customers, assets or documents. One primary branch per employee is supported; multi-branch workforce, branch-specific data authorization and workflows remain future work. Migration rollback refuses to delete existing branch configuration. Added branch integration tests; latest CI and deployment remain pending.


### Fourth increment — shared appearance and form foundations

Branch increment at 6a6cd02 passed 33 backend/integration tests, four frontend access tests, browser acceptance and CI image build ([CI](https://github.com/hsdarestani/taskservice/actions/runs/46260182915)). The appearance layer now supports system/light/dark preferences, persisted locally and synchronized across open tabs. The setting is available in customer, platform, workforce and access/login headers. A centralized palette introduces foreground, surface and border color tokens for the five existing stylesheets; stripping token wrappers reproduces their previous light declarations exactly. The new common component layer adds responsive control sizing, focus and validation feedback, small interaction transitions and reduced-motion overrides. Searchable selection now rejects non-selected free text, supports Home/End keyboard navigation and localizes validation. Document language and appearance initialize before React rendering. Added theme unit tests and browser checks across customer intake, platform and workforce/account views, including screenshots, viewport overflow and preference persistence.

This is a first design-system increment, not a complete visual redesign or accessibility audit. Theme contrast, component-level visual QA and the latest CI remain pending. Full DE/EN coverage, reusable form primitives throughout existing workflows, and complete deployed role acceptance are still outstanding.


### Fifth increment — owner workspace localization and responsive QA

The appearance increment at 03be236 passed all 33 backend/integration and five frontend tests, browser QA and CI image build ([CI](https://github.com/hsdarestani/taskservice/actions/runs/46261718119)). Browser-discovered mobile header overflow and customer header contrast assertions were corrected without relaxing viewport or color expectations. This verifies the sampled customer intake, platform and workforce/account dark-mode scenarios, not every visual component or WCAG contrast pair.

A shared owner dictionary now localizes platform overview, company directory/lifecycle forms, audit action labels, feature and plan policies, branch lifecycle and assignments, scoped restrictions, and service form editor controls and feedback. German and English feature labels are selected from API definitions. Date presentation follows the selected locale while retaining Europe/Berlin. User-entered content, IDs, historical audit reasons, and backend messages are intentionally unchanged. The service form editor also locks editing during save to avoid losing concurrent changes. Browser QA checks switching languages and retaining the unsaved customer instructions. Latest localization CI remains pending. Initial administrator onboarding, remaining customer/technician/company forms, localized API errors, and complete live acceptance remain outstanding.


### Sixth increment — public, customer and workforce localization

The owner localization increment fc27b90 passed full CI ([CI](https://github.com/hsdarestani/taskservice/actions/runs/46262224807)). The customer/workforce increment cd8fdcb passed full CI with English browser navigation, service search, request draft, company and technician dashboard and customer-account checks ([CI](https://github.com/hsdarestani/taskservice/actions/runs/46262855278)). Shared language controls now appear in customer, login/access and staff headers. The common translation catalog covers request and account screens, service discovery and intake, status/action labels, reports, invoice processing, chat, team permissions, invitation and native identity forms, plus the 18 electrical category labels. Known backend validation messages are localized in the shared API client; unfamiliar server messages are preserved rather than invented. Backend status/problem codes, business data and customer-authored content are unchanged. Dates retain Europe/Berlin. Added browser checks for branch creation and duplicate-name error in English. The final error-localization revision and live deployment remain unverified.

Remaining product-wide polish includes exhaustive per-component visual and accessibility review, full coverage of every backend/error edge case, translation of editable tenant content as a separately designed capability, broader searchable selectors, and authenticated live role acceptance. V3.1 is not the complete SaaS roadmap; V3.2 electrical inspection and subsequent business modules remain separate.


## V3.2 — Electrical inspection foundation

V3.1 revision 61566c6 was successfully deployed to the synthetic demo, including encrypted local backup/restore, database migration and public language/theme/browser checks ([release](https://github.com/hsdarestani/publisher/actions/runs/46263696127)).

The first inspection increment introduces migration 015 (tenant-isolated inspection and append-only revision history), a default-off feature controlled by global/plan/company/branch/role/member policies, and a bilingual inspection tab on authorized request details. One inspection per request links to a registered asset selected by a company administrator. Assigned technicians and administrators can save draft evidence and submit a manually assessed result with measurement rows, instrument identification, test basis, observations and defects. Independent company staff with the existing report review permission can return or approve documentation; approval does not change a failed measurement assessment. Revision and idempotency checks, tenant boundaries, audit records and historical snapshots are enforced. Customer and unassigned technician access is denied. CI and deployment are pending.

These are documentation workflows, not verified VDE/DGUV-specific test protocols or a safety certificate. Qualified inspector and reviewer verification, instrument calibration registry, structured standard-specific templates and thresholds, multiple inspections per asset/request, defect lifecycle, reinspection scheduling, signed versioned PDF, and authorized customer publication remain future work. No automatic compliance verdict or electrical safety clearance is issued.

### V3.2 corrective action documentation

The inspection branch incorporates the deployed UI recovery (workspace chooser, high-resolution hero and paired theme contrast). Inspection asset selection now uses explicit accessible control labels and debounced searches. The previous combined browser suite passed 33 of 34 backend/integration scenarios; the new inspection browser scenario stopped at the asset selector and is being retested, not accepted yet.

Migration 016 adds a separate corrective-action record to an approved inspection with documented defects. Assigned technicians and administrators can document corrective measures; an independent reviewer with report review permission can return or accept the documentation. Every change is recorded through the existing revision, idempotency, tenant and audit safeguards. The original inspection evidence, result and status remain unchanged; reviewed corrective documentation is not a successful reinspection or safety clearance. This increment supports one consolidated corrective action record per inspection with revision history, not individual defect tickets, attached evidence, due-date tracking or reinspection scheduling. Browser and integration tests are extended; latest CI and deployment remain pending.

### V3.2 instrument register and calibration evidence

The corrective-action increment passed complete CI at cc3e181 ([run 46280627650](https://github.com/hsdarestani/taskservice/actions/runs/46280627650)). Migration 017 introduces immutable instrument versions, tenant isolation, admin-only writes, serial uniqueness, documented calibration dates and certificate references, deactivation, and paginated calibration history. Company navigation exposes the register subject to the inspection policy. Assigned technicians can search instruments from the bilingual inspection form. A linked instrument requires the current instrument revision, an active record, and a measurement date within the documented interval and not in the future. The server copies the selected instrument identity and calibration metadata into the inspection revision, independently of later register changes. Manual instrument entry remains explicitly unmatched to the register, not verified calibration. Certificate references are recorded data, not authenticated certificates; attachments, automatic renewal alerts and proof of examiner qualification are not yet implemented. The backend foundation passed CI at 92ab4e4; combined UI and new acceptance checks are pending after a corrected JSX compile error. No V3.2 deployment has taken place.


### V3.2 recorded qualification and authorization

Instrument register and inspection calibration workflow passed complete CI at bb448de ([run 46282116064](https://github.com/hsdarestani/taskservice/actions/runs/46282116064)).

Migration 018 stores append-only qualification versions linked to company workforce members. Company admins can record a qualification title, evidence reference, documented validity dates, one or more of the four inspection types, inspection/review authorization, and active status. Changes are tenant-isolated, revision checked, idempotent and audited. This is one consolidated authorization record per staff member with a historical revision trail, not a multiple-certificate registry. Admins may record their own declared qualifications; this is an auditable company attestation rather than independent credential verification.

For the not-yet-deployed inspection module, valid recorded authorization is mandatory at submission, approval and corrective-action approval. Scope and dates are checked server-side and a version snapshot is included in the immutable action history; linked measurement dates are additionally checked on submission. Manual instrument entry has no separately verified measurement date. Draft saving and return-for-correction remain available under existing role permissions. Qualification records never replace role permission, active membership, assignment, tenant boundaries or independent-review restrictions. Authenticity, legal recognition, scope of professional competency under German law, uploaded proof files and expiry notifications remain outside this increment. New API and browser acceptance tests have been added, but the combined qualification increment is not yet CI-verified or deployed.


### V3.2 inspection deadline planning and reinspection

Qualification API tests passed at ab01458 ([run 46283257944](https://github.com/hsdarestani/taskservice/actions/runs/46283257944)); subsequent full qualification browser checks exposed mismatched English search wording and an incorrectly nested relative row locator. Both test selectors have been corrected; the combined suite must still pass.

Migration 019 adds append-only tenant-scoped inspection schedule versions. The company workspace includes a searchable deadline register with open, overdue, next-30-days, closed and cancelled views. Administrators create a periodic schedule from a reviewed clean inspection, or a one-off reinspection from an approved inspection with failure, inconclusive assessment or documented defects. Deadlines and intervals (1–120 months for periodic plans) are explicitly set by the company; they are not statutory defaults. Each open schedule can be rescheduled or cancelled with a recorded reason, revision and audit trail. Completion requires a distinct, subsequently approved, defect-free inspection of the same asset, with the corresponding periodic or repair template; correction documentation alone is not sufficient. A completed periodic cycle advances from the recorded approval date by its configured interval; reinspection closes. Duplicate open schedules of the same type/asset and reuse of a completion inspection are rejected. All writes use existing feature policy, role, concurrency and idempotency safeguards. The register provides links to baseline and completed requests. It is a deadline register, not automatic dispatch booking, a calendar grid, a reminder service or a legally validated interval calculator. New API and dark-mobile browser tests are added; integrated validation and deployment remain pending.


### V3.2 immutable inspection PDF protocols

The qualification, instrument and deadline planning browser/integration suite passed at aae4b18 ([run 46289748575](https://github.com/hsdarestani/taskservice/actions/runs/46289748575)).

Migration 020 adds tenant-scoped, insert-only archived PDF files linked to the exact inspection history revision. An independently authorized reviewer must explicitly confirm the approval; the same applies to corrective-action approval. Submission and approval record the authenticated staff name, timestamp and qualification evidence in history. The approval transaction renders an A4 German-language PDF with asset identity, professional assessment, measured values, calibration metadata, findings, qualification references, and approval attestations. A later correction approval creates a new archived version rather than replacing the initial report; the original professional assessment does not change. The archive stores SHA-256 checksums and checks the content before download. Only company staff or the assigned technician with the inspection feature available can download; downloads are audited. This is an internal archive with authenticated acknowledgements, not a cryptographic signature, qualified electronic signature, customer publication, or legally validated standard-specific protocol. PDF rendering is synchronous and bounded by the 1 MiB archive limit; rendering failure prevents the approval transaction from committing. CI includes content extraction, rendering, hash and access checks. Combined PDF CI passed as recorded below; human visual review of rendered pages remains outstanding.

### V3.2 customer protocol publication

The complete internal PDF archive, extraction and browser download checks passed at fcf57dc ([run 46293750207](https://github.com/hsdarestani/taskservice/actions/runs/46293750207)). Migration 021 stores a separate immutable customer PDF and append-only publication events. The customer copy omits staff names, internal approval reasons, qualification evidence and internal calibration certificate reference, plus measurement notes; technical assessment, values, conditions, findings and reviewed corrective measures remain. A publisher with report.publish permission must review the current customer PDF and confirm publication to the linked customer account. Technical free text may contain personal or sensitive information; the publisher must check it before sharing. The server checks document integrity, current version, feature policy and recipient binding; replacement or revocation blocks subsequent access to earlier copies. Customer read endpoints expose only the published revision and timestamp, not internal history. Revocation remains permitted for the authorized publisher after feature disablement; it cannot recall downloaded copies. The UI adds a dedicated customer protocol tab for authorized publishers and linked customers. No email or push notification is generated by publication in this increment. Combined API and browser redaction/publication tests passed in the final V3.2 validation below. The feature remains opt-in.


### V3.2 verified synthetic demo release — 2026-11-29

The final source revision `f8da6593d64079fe4740402550a4faefe4f155b5` passed [full CI](https://github.com/hsdarestani/taskservice/actions/runs/46294536027), including PostgreSQL integration, frontend access, Chromium, archive extraction and customer publication/revocation, disposable restore, dependency audit and image build. [PR #7](https://github.com/hsdarestani/taskservice/pull/7) merged into the integration branch at `2e403f3`; the merged tree matched the tested source.

The first [demo release attempt](https://github.com/hsdarestani/publisher/actions/runs/46295006856) migrated and started matching API/worker images, but a superseded dark-theme assertion caused automatic application rollback. The previous images and readiness were verified; this was an application rollback, not a reversal of the additive database migrations. [Publisher PR #141](https://github.com/hsdarestani/publisher/pull/141) retained the canonical public and current, more comprehensive UI smoke checks and removed the conflicting older invocation.

The [second release](https://github.com/hsdarestani/publisher/actions/runs/46296316783) completed at 18:39 UTC: encrypted host-local backup and isolated restore, migration, exact API/worker image verification, public smoke, workspace chooser, language/theme persistence and access gates passed. Deployed revision is the tested source above.

The [authenticated live demo smoke](https://github.com/hsdarestani/publisher/actions/runs/46300368656) passed at 19:21 UTC. It verified matching deployed revisions, synthetic platform operator MFA, company admin, independent reviewer, technician, second-company admin, foreign request/publication denial, anonymous access denial and default-off inspection policy. No business records or feature policies were modified. This was a role/access smoke with inspection disabled, not a live end-to-end inspection acceptance.

Outstanding release gates:

- Isolated opt-in demo acceptance with real native sessions: create synthetic assets, qualifications and calibration evidence; perform inspection, independent approval, corrective action, scheduling, archived PDF, customer publication, replacement and revocation. Verify customer redaction and tenant isolation, with explicit test data and cleanup/policy restoration.
- Email/push notifications on publication are not implemented. Demo mail must remain disabled; production delivery needs separate verification.
- Human review of PDF layout and legally applicable protocols/signature requirements. Authenticated approval is not a legally qualified electronic signature.
- Commercial deployment requires measured capacity and verified off-host recovery. The standard production preflight [run 46299424670](https://github.com/hsdarestani/publisher/actions/runs/46299424670) stopped at the capacity gate despite healthy services; do not bypass it. Host-local encrypted backups are restricted to the synthetic demo.
- The inspection feature remains default-off; no real-customer activation is authorized by this release record.
