# TaskService UI and UX design system

TaskService uses its blue and navy identity, neutral surfaces and a shared control vocabulary. The current CSS foundation is `theme-palette.css` and `design-system.css`. Use the shared `ThemeControl`, `LanguageControl`, `SearchableSelect` and existing page and form components before introducing a new pattern.

| Pattern | Acceptance |
| --- | --- |
| Hierarchy and typography | Name the current task and group related actions. Use headings and restrained emphasis for status and next action. Give technical details their own labeled region. |
| Actions and feedback | Use a primary action for the next deliberate step, secondary actions for alternatives and a distinct confirmation for consequential changes. Keep status text and feedback accessible. Provide loading, empty, retry, success and error states. |
| Search, tables and selectors | Label search and filters. Announce loading and results, preserve deliberate filters, and support keyboard selection and Escape. Keep data available on narrow screens through stacked cells or a scoped table scroller. |
| Forms and dialogs | Use persistent labels, accessible errors, focus visibility and form state on recoverable failures. A modal returns focus to its invoking control. Permission checks run on the server. |
| Appearance and motion | Use the shared palette and support Light, Dark and System. Check both foreground/background contrast and focus visibility. Respect reduced motion. |
| Language | Provide German and English interface strings, accessible names and known errors. Preserve entered business text. Use Europe/Berlin for service scheduling with locale-aware presentation. |
| Device coverage | Exercise 390, 768, 1024 and 1440 CSS pixels in Chromium as the baseline. Verify keyboard order, focus, layout stability and document overflow. Record emulation, browser engine and any actual physical-device runs separately. |

| Portal | Design priority |
| --- | --- |
| Platform Admin | Find the right company, understand effective controls and identify audited configuration changes. |
| Company | Surface actions requiring attention: triage, dispatch, inspection review and document publication. |
| Technician | Place today's assignments and status actions first. Keep report and inspection evidence entry usable at 390 px. |
| Customer | Make service selection, intake, the status timeline, appointments, messages and downloads easy to locate. Keep unpublished staff content outside the response. |

Use [visual-regression.md](visual-regression.md) for historical references and the [acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) for current evidence. A screenshot records a rendered state. Layout assertions, visual review, keyboard testing and physical-device evidence each require their own result.
