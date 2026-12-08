# V4.0 visual QA evidence checkpoint

**Revision:** `fc5721fa0f99f2ade9a1e44db48037cf829aa4ab`, [CI 47551070793](https://github.com/hsdarestani/taskservice/actions/runs/47551070793). This validated the exact source tree merged in PR #46. The [original screenshot archive](https://github.com/hsdarestani/taskservice/actions/runs/47551070793/artifacts/15946275100) contains native-session Chromium captures of disposable PostgreSQL fixtures, including document renders, theme/language states and workflow steps. The panels below are reduced contact sheets made from those real captures, not renderings of a proposed design. Full originals in the CI archive remain the reference.

## Current live public evidence · 8 December 2026

The deployed API and worker use `084ee85aaaf37a9461161793839f70975c40ee9b`. Both the public product site and the standard branded customer landing rendered in the off-host desktop browser. The public mobile evidence at 360 and 390 CSS px shows the product hero stacking with its primary action and the branded home retaining the request action, search and mobile navigation. The site labels its embedded product previews as test images. [Publisher public capture](https://github.com/hsdarestani/publisher/actions/runs/48018694428/artifacts/16148728092)

[Publisher 48113143705](https://github.com/hsdarestani/publisher/actions/runs/48113143705) passed the hosted service and inspection flow, then hit its 210-second deadline after beginning the platform phase and before creating the first browser context. Sign-in and visual assertions had not started. The Chromium startup root cause remains undetermined. The disposable fixture was retired. [Publisher 48119324817](https://github.com/hsdarestani/publisher/actions/runs/48119324817) verified a persistent presentation tenant and the held-delivery setting through host-side native sessions. All signed-in live desktop and mobile captures, the browser PDF check and the timed rehearsal remain pending.

## Historical 390 CSS pixels

![Four actual Chromium portal captures at 390 px: platform, company, technician, customer](qa/v4-rc/mobile.jpg)

The Company form controls use the available width. The Technician and Customer portals show compact mobile navigation and readable request state badges. The Platform capture is scrolled to the readiness and company summary. The red readiness message is intentional in this disposable deployment configuration. These screenshots do not prove physical device ergonomics.

## Historical 768 CSS pixels

![Four actual Chromium portal captures at 768 px](qa/v4-rc/tablet.jpg)

The Company queue adapts its search, filters and table. The Technician day view keeps direct access to jobs and team communication; the Customer list remains readable. Platform summary and directory panels are vertically arranged.

## Historical 1024 CSS pixels

![Four actual Chromium portal captures at 1024 px](qa/v4-rc/laptop.jpg)

The workforce portals transition to persistent left navigation and an operational content region. Customer identity and branding remain in the header. The captured Company queue shows filter and table alignment.

## Historical 1440 CSS pixels

![Four actual Chromium portal captures at 1440 px](qa/v4-rc/desktop.jpg)

The desktop captures use the shared navy sidebar and page hierarchy. The Company capture shows team management rather than the queue; this is a different workflow state, not a same-state pixel-diff comparison. The Technician content is deliberately centered and the Customer list retains clear status indicators.

## Functional and visual verification scope

After the mapping workspace increment, [PR #47](https://github.com/hsdarestani/taskservice/pull/47) passed [CI 47552114150](https://github.com/hsdarestani/taskservice/actions/runs/47552114150), including the tenant-scoped connection list test, the native company session and the held-state browser screen. The exact [after screenshot collection](https://github.com/hsdarestani/taskservice/actions/runs/47552114150/artifacts/15946990312) is linked to source `808ad586ee0bdbcab31a95d5f8a0e35e944bed48`. The new 390 px mapping panel does not expose a binding or retirement action in the no-configured-connection demo state:

![Actual 390 px company mapping panel after PR #47](qa/v4-rc/company-mappings-held-390.png)

The before state in PR #46 had the signed inbox and outbound delivery controls but no mapping panel. The after capture verifies the new empty state and readable text. Complete native browser acceptance of editable configured connections and real partner reconciliation remains separate.

The same CI run produced actual evidence of the full authenticated service journey, branding controls, booking, linked customer correction/export, inspection review and PDF pages, controlled delivery recovery with external delivery held, and the original role/tenant boundaries. Earlier [PR #42 browser test](https://github.com/hsdarestani/taskservice/actions/runs/47536714659) is the baseline for the improved mobile chooser, onboarding and status badge layouts. That work and the later mapping UI must retain the existing overflow, keyboard, locale and appearance assertions; screenshots alone are not a substitute for functional tests.

Outstanding: comprehensive screen-reader and accessibility testing across all dialogs and pages, physical iOS/Android and field testing, same-state screenshots for every changed screen in subsequent revisions, and customer/operational approval. This report does not certify full WCAG compliance or commercial acceptance. The public customer landing was separately inspected on 5 December; its branded service catalog and account gate rendered, with email held.
