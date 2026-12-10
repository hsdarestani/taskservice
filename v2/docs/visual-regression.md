# TaskService V2 visual and workflow checks

The live Worker response at `taskservice.smarbiz.sbs/` was saved without mutation. Its HTML matched `frontend.html` on main byte for byte (SHA-256 `946ca96e86b21fd622f02c6fb0ed6f78dae42092c59698e182ca8df312baa8a4`). Chromium rendered that response with the corresponding service photographs. V2 screenshots were taken against a separate loopback HTTPS process with migrations and synthetic PostgreSQL data.

| Check | 390 px | 768 px | 1366 px | Outcome |
| --- | --- | --- | --- | --- |
| Consumer home and category images | Compared | Compared | Compared | Restored navy wordmark and blue promotional panel, category-first hierarchy and three image-led service cards. |
| Service search and empty state | Exercised | Exercised | Exercised | Search matches service names and practical search terms. Results and reset follow customer input. |
| Three-step intake wizard | Compared | Compared | Compared | Category preselection, progress, validation, keyboard focus, Escape, back navigation and retained attachments checked. |
| Photo submission | Exercised | Exercised | Exercised | API creates the request with photos. A separate authorization test exercises scanning, quarantine and download isolation. |
| Company operations workspace | Exercised | Exercised | Exercised | Data-backed request table, search, sorting, tenant team invitations and dispatch use real API endpoints. |
| Technician workspace | Exercised | Exercised | Exercised | Assigned work, daily-planning section, mobile navigation and report workflow. |
| Platform administration | Exercised | Exercised | Exercised | Synthetic operator creates a company, queues its first admin invitation and sees the audit entry. |
| Customer account | Exercised | Exercised | Exercised | Claim and account isolation are API-tested. OIDC code exchange and PKCE were exercised with a signed synthetic provider. Production identity and mail delivery remain separate gates. |
| Chat, scheduling, reports and invoices | Mixed viewport coverage | Pending additional combinations | Mixed viewport coverage | Existing SignalR, appointment, review, publication and private invoice test coverage remains in place. |

Manual review follows the viewport screenshots for spacing, focus, service imagery, visible headings, contrast and scrolling. Physical-device keyboard and screen-reader review, legal content, design acceptance and production rollout remain open.

## V3.2 native-session inspection acceptance, 3 December 2026

The inspection acceptance harness runs against a disposable PostgreSQL 18 database with the deployed schema and actual native sign-ins in isolated HTTPS browser contexts. Temporary company, technician, independent reviewer, publisher, customer, unrelated customer and second-company accounts use synthetic data. Workforce uses the synthetic demo password-only configuration. The separate platform test verifies native operator TOTP and cookie revocation. External mail stays disabled, and the fixture asserts one held notification per successful publication.

| Viewport | Verified state |
| --- | --- |
| 390 px | Dark technician evidence, feedback contrast, measured values and mobile deadline planning |
| 768 px | Customer protocol selector, authenticated download and replacement and revocation behavior |
| 1024 px | Company publication confirmation, newest version, download and layout |
| 1440 px | Company register, QR passport, staff qualification and instrument setup, independent review and internal archive |

A twenty-measurement fixture produced two A4 pages in each of four variants. Visual review covered all eight pages and found readable measurement rows and footers, balanced page breaks and no visible clipping in the fixture. The browser test checks page numbering and required text, original-file hash preservation and equality between the approved customer rendition and downloaded bytes. Cross-company, unrelated-customer and private-record access are denied. Clean reinspection completion and recurring deadlines are covered by the disposable API fixture. This run uses Chromium viewport emulation. Physical devices, production IAM and standards-specific protocols require separate evidence.

The next inspection fixture adds native-session closure of an overdue reinspection. It authorizes the technician and independent reviewer for repair work, submits and approves a clean result via the inspection API, and closes the outstanding deadline through the company portal. The same fixture exercises document email preferences in the customer account at 768 px. SMTP remains held throughout.

## V3.4 four-viewport workspace audit

The Chromium audit covers platform overview and company management, the company operations dashboard, the technician assignment dashboard, the customer account, and the authorized request tabs at 390, 768, 1024 and 1440 CSS pixels. It captures screenshots and checks overflow at each width. The desktop request tabs verify keyboard Home and End focus and selected state. The signed-in dashboard checks exercise system appearance changes at 1024 px and retain the mobile dark and light contrast checks.

The 768 px account review found two layout issues. The workspace chooser now uses two columns at tablet widths, and the document email control uses a compact checkbox aligned with its label inside a 44 px row. The inspection browser asserts the rendered control and chooser geometry. The audit uses Chromium and disposable service data. Physical iOS and Android coverage and a comprehensive accessibility review remain pending.
