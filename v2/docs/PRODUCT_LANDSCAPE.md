# TaskService product landscape

TaskService gives electrical service companies a branded portal for the journey from service request through dispatch, on-site work, electrical inspection, independent review, document publication and customer notification. A company can operate independently and later enable an authorized integration.

| Portal | Primary users | Responsibilities |
| --- | --- | --- |
| Platform Admin | Platform operators | Provision and govern companies, manage feature and plan settings, branches and branding, and monitor operations. Configuration authority does not confer access to company business records. |
| Company | Tenant administrators, dispatchers, qualified reviewers and designated publishers | Triage and assign work, plan appointments, maintain customers and assets, review evidence, publish approved documents and collaborate with the workforce. |
| Technician | Assigned field staff | See today's assignments and upcoming appointments, update arrival and work status, record time and consumed materials, capture inspection evidence and use authorized equipment records. |
| Customer | Guests and verified customers | Discover services, submit and track a request, confirm appointments, communicate and retrieve documents published to their account. |

## Requirements and decision history

| Source | Status and use |
| --- | --- |
| ZIEMER architecture proposal v2.0, 20 November 2026 | Read the supplied 32-page copy. Pages 3–10 define the proposed product and architecture, 11–15 tenant and identity boundaries, 16–19 the service workflow, 20–24 contracts and integration, and 25–30 operational and acceptance expectations. The supplied copy has SHA-256 `8535334e529a19832164fcd2d22e40708384dcccc648f6204894b8f82bc7f69f`. The [historical tracker](V2-traceability.md) identifies a different file hash. Reconciliation used the dated content and page references. The confidential proposal is retained outside this public repository. |
| User confirmation, 3 December 2026 | Electrical service companies only, four role-specific portals, comprehensive company-level Super Admin feature controls, professional shared UX with advanced search and responsive layouts, restrained motion, preservation of the C# and multi-tenant infrastructure, and SCC conditional on authorized documentation and access. |
| Product completion brief, 3 December 2026 | Delivery priorities and acceptance requirements for V3.2 through V4.0. Electrical asset and inspection detail, device notification preferences, and the expanded portal polish are completion requirements from this brief. |
| Repository implementation and PR history | Internal engineering choices and verification evidence. Native demo identity, feature defaults, the hosted demo checkpoint policy and historical CI reports are recorded as implementation or operations decisions. |

Formal meeting minutes were unavailable. ZIEMER's commercial role, production identity provider, hosting responsibilities, legal review and SCC ownership agreements remain open. The proposal's example endpoints and numerical operating targets remain design recommendations until agreed.

Working time, consumed materials, qualifications, operational equipment, and existing document downloads belong in the service flow. Comprehensive inventory, procurement, suppliers, fleet, payroll, general HR and independent accounting are outside the roadmap. Retain existing business data and functionality.

See the [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md), [target architecture](TARGET_ARCHITECTURE.md), [delivery roadmap](PRODUCT_COMPLETION_ROADMAP.md) and [design system](UI_UX_DESIGN_SYSTEM.md).

## ZIEMER demonstration and customer acceptance

The active presentation tenant is **Elektroservice Rhein-Main · ZIEMER-DEMO**. It contains a completed electrical inspection with customer PDF version 5, a scheduled lighting service request, and separate workforce, reviewer and customer accounts. This hosted fixture is separate from the retired disposable acceptance tenants. Mail, Push and integration deliveries retain their existing demo holds. [Publisher 48119324817](https://github.com/hsdarestani/publisher/actions/runs/48119324817)

The deployed product website and public customer landing were rendered off-host on desktop and reviewed in hosted 360 and 390 CSS-pixel captures. Signed-in portal visual acceptance and the timed presentation rehearsal remain pending. The [visual QA record](V4_VISUAL_QA.md), [demo runbook](DEMO_SCENARIO.md) and [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) track those gates. Commercial rollout additionally requires the approved pilot scope, independent security and off-host recovery, a legal and specialist sign-off, authorized delivery providers and any agreed SCC access.
