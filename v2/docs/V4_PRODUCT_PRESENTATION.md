# V4 product presentation

## Experience separation

| Entry | Purpose |
| --- | --- |
| `/` | Public TaskService software product narrative: workflow, workspaces, electrical inspections, White Label, tenant access and integration architecture. The demo chooser is shown only when the session advertises a configured synthetic demo. |
| `/service` | Existing configured default-tenant entry, retained for the installed application's start URL and generic reauthorized notification click. |
| `/unternehmen/{slug}` | Company-branded service discovery, existing catalog and request wizard. Synthetic environments retain an explicit test-data notice; the product demo role selector is on `/` rather than the customer homepage. |
| `/plattform`, `/unternehmen/{slug}/betrieb`, `/unternehmen/{slug}/technik`, `/unternehmen/{slug}/konto` | Existing role-specific authenticated workspaces and authorization. |

The host-binding middleware continues to resolve approved tenant aliases before canonical routing. The redesign does not modify identity, tenant-resource access, release gates, delivery holds or external integration authorization. The root is route-split from the operational application to avoid downloading workplace modules for product discovery.

## Visual provenance and acceptance

The production-facing illustrations are actual disposable-tenant Chromium captures from the successful [PR 55 validation](https://github.com/hsdarestani/taskservice/actions/runs/47691220200), not invented dashboard data. They are resized to WebP from `betrieb-overview-desktop.png`, `platform-companies-1440.png`, `technik-dashboard-1440.png` and `konto-dashboard-1440.png` in the [QA artifact](https://github.com/hsdarestani/taskservice/actions/runs/47691220200/artifacts/16005002745). The presentation labels them as test-environment captures; they precede this redesign increment.

The product browser acceptance exercises 360, 390, 768, 1024, 1440 and 1920 CSS pixels; German and English, light and dark, screenshot selection, keyboard skip, sampled contrast, image decoding and document width. The existing guest and native-session browser suites cover authenticated workflows separately, with the six viewport widths on the role dashboards. Browser emulation is not a physical-device test or complete accessibility audit.

Local candidate verification used the actual built React application with explicitly synthetic read-only frontend fixture responses: six product widths plus 30 captures of the tenant home and four role dashboards. The production frontend build and nine existing access, theme and notification-receiver unit tests passed. These local fixture renders verify visual layout only; they do not prove backend authorization, native-session acceptance or deployed revision. The complete CI, visual comparison against matching authenticated browser states, and Publisher release remain mandatory.

The presentation makes no claims about commercial customers, certification, approved protocols or existing SCC connectivity. The legal provider information, authorized external test recipients, production IAM, DNS/TLS acceptance, operational agreements and independent recovery stay subject to their existing release gates.
