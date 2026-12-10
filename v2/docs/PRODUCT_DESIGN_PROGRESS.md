# TaskService product design checkpoint

The protected demo was verified previously at `ee0c1770b8ef9288b88a7193d965295bfdf54471`. This branch starts at the equivalent merge tree `df302593487597f13cec5af107c0af2d6ad9407d` on `codex/taskservice-v2-core`. The repository default branch is the earlier Cloudflare app. The candidate revision is the tip of `codex/premium-product-design`.

## Visual baseline

[Hosted signed-in evidence](https://github.com/hsdarestani/publisher/actions/runs/48609702046/artifacts/16436840790) covers the platform overview and company settings, all six demo roles, ERP response and document access, self-registration, prospect conversion, and the showroom in mobile dark mode. [Hosted public evidence](https://github.com/hsdarestani/publisher/actions/runs/48609702046/artifacts/16436645821) covers marketing, showroom and company service pages. The signed-in baseline showed little difference between company and ERP administration, repeated layouts for customer and prospect accounts, flat role selection, and a platform screenshot taken before data loaded.

## Screen inventory

| Entry point | Implemented screens and major states | Checkpoint |
| --- | --- | --- |
| `/` | Product introduction, workflow, four role previews, capabilities, public demo links and footer | Baseline reviewed |
| `/demo` | Edition selection, six role anchors, presenter access and setup, ERP integration, timed walkthrough, unavailable/launch messages and demo privacy | Baseline reviewed |
| `/plattform` | Overview and system readiness, directory and creation, search and fixture/archive filters, feature and tariff policies, installation registry, change log | Shared shell |
| `/plattform?unternehmen=…&bereich=…#companies` | Summary, activation and access, profile/branding, plan and scope, domain and location, catalog/forms, ERP, security, privacy, audit, advanced settings | Shared shell |
| `/unternehmen/:slug/betrieb` | Standalone service overview, queue filters, dispatch calendar, customers/assets, inspections, instruments, qualifications, technician directory, team, integrations, edition and company chat | Shared shell |
| `/unternehmen/:slug/betrieb` (ERP) | Portal overview, request inbox and prospect filters, portal appearance and categories, customer contacts/invitations/registration, sync and mappings, feature policies and team | Shared shell |
| `/unternehmen/:slug/technik` | Assigned work, daily calendar, arrival and task completion, checklist/inspection, working availability, reports and photo evidence, team chat | Shared shell |
| `/unternehmen/:slug` | Tenant service catalog, category selection, accessible guided intake form and confirmation, ERP registration entry | Baseline reviewed |
| `/unternehmen/:slug/konto` | Request list, appointment/status information, ERP documents/preview, authorized contact management, sessions, notifications and privacy export | Baseline reviewed |
| `/unternehmen/:slug/anfragen/:id[?ansicht=konto]` and staff detail URLs | Request details, status/actions, messages, appointment, customer correction, asset links, review/publication, reports, attachments and invoice download | Shared staff shell |
| `/unternehmen/:slug/kundenregistrierung[/:id]`, `/kundeneinladung/:id`, `/erp-start/:id`, `/einladungen/:id` under tenant prefix | Existing-customer self-registration, verification, invitation or account connection, staff invitation, prospect intake/review/conversion | Baseline reviewed for ERP registration |
| `/anmelden`, workspace gates and offline page | Login, MFA, magic link, recovery, account setup, permission check, denied and unavailable states, demo privacy and offline fallback | Shared loading and error primitives |
| `/unternehmen/:slug/anlagen/:id`, `/anfragen/:id/bestaetigen` under tenant prefix | Asset passport and request-claim states | Inventory |

## Design foundations

- Deep navy staff navigation, paired blue/neutral light and dark surfaces, and semantic green/amber/red feedback. Business values use tabular figures and position cues as well as color.
- Existing CSS token aliases are retained so new surfaces and legacy feature panels share one theme. New components live in `web/src/ProductUI.tsx` and `web/src/product-ui.css`.
- Workspace content uses fluid gutters and a capped reading area. Technician navigation stays at the bottom on phones. Role availability continues to use the established server and feature gates.
- Existing dialog animation and reduced-motion behavior are reused. Existing user language and theme selection remain available.

## Candidate implementation

- The marketing site introduces both editions and retains the four product preview roles. The showroom has edition imagery, the existing MFA-gated role launch, and a stepped 10- or 25-minute presentation with progress and a resumable step.
- The platform dashboard uses real directory totals, the edition distribution, system status and recent changes for listed portals. The directory preserves its server-side fixture and archive filters.
- Standalone shows scoped operational counts and upcoming work from the loaded request page. ERP shows actual synchronization and delivery status, with a separate portal-focused overview.
- Customer and prospect accounts have role-specific headers, visible next actions and distinct request status. ERP document controls retain the original authorized preview and download paths. Technician navigation and request detail receive mobile layout and touch-target updates.
- The frontend build and all nine frontend access/theme/push tests passed on the foundations. A local Chromium/.NET/PostgreSQL run passed the initial commercial presenter, tenant isolation, and ERP document/registration browser checks. The expanded candidate needs a new verification run.
- Existing hosted and local browser captures are source evidence for previews. Replace preview crops with the final candidate before shipping.

## Release and next checkpoint

1. Build and verify local authenticated browser acceptance on disposable PostgreSQL.
2. Apply role-specific dashboards, then use fixture screenshots for the marketing and showroom previews.
3. Review major routes at 1920×1080, 1440×900, 1280×800, 1024×768, 768×1024, 390×844, and 360×800, in both themes. Record screenshot provenance and interaction coverage.
4. Open the PR against `codex/taskservice-v2-core`, run final CI, and use the protected Publisher workflow after approval. Verify API, worker, public assets and hosted browsers at the deployed revision.

No release has been requested for this checkpoint.
