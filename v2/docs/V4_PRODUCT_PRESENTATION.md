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

The illustrations embedded on the product website are disposable-tenant Chromium captures from the successful [PR #55 validation](https://github.com/hsdarestani/taskservice/actions/runs/47691220200). They are resized to WebP from `betrieb-overview-desktop.png`, `platform-companies-1440.png`, `technik-dashboard-1440.png` and `konto-dashboard-1440.png` in the [QA artifact](https://github.com/hsdarestani/taskservice/actions/runs/47691220200/artifacts/16005002745). They depict the application before the redesign. The ZIEMER slide deck requires screenshots captured from the verified hosted release.

The product browser acceptance exercises 360, 390, 768, 1024, 1440 and 1920 CSS pixels; German and English, light and dark, screenshot selection, keyboard skip, sampled contrast, image decoding and document width. The existing guest and native-session browser suites cover authenticated workflows separately, with the six viewport widths on the role dashboards. Browser emulation is not a physical-device test or complete accessibility audit.

[PR #56 CI](https://github.com/hsdarestani/taskservice/actions/runs/48017408293) passed all 64 .NET tests and the access, frontend build, database restore, audit, image and isolated deployment checks at `084ee85aaaf37a9461161793839f70975c40ee9b`. The [isolated browser artifact](https://github.com/hsdarestani/taskservice/actions/runs/48017408293/artifacts/16148223816) records the release revision's tested states. The [release status](V4_RELEASE_STATUS.md) tracks deployed evidence.

[Publisher cutover 48018694428](https://github.com/hsdarestani/publisher/actions/runs/48018694428) verified the same API and worker revision and exact public asset bytes. Its [live evidence artifact](https://github.com/hsdarestani/publisher/actions/runs/48018694428/artifacts/16148728092) contains the canonical product and branded tenant pages at 360, 390, 768, 1024, 1440 and 1920 CSS pixels. The run separately verified native-session role access and the complete isolated service and inspection journey. The presentation's signed-in views and presenter-led rehearsal require separate browser evidence on the live demo.

The presentation makes no claims about commercial customers, certification, approved protocols or existing SCC connectivity. The legal provider information, authorized external test recipients, production IAM, DNS/TLS acceptance, operational agreements and independent recovery stay subject to their existing release gates.
