# TaskService design system

TaskService pairs a deep navy navigation surface with blue actions, calm neutral work areas and direct German copy. Platform, service operations, field service and the customer portal share the same foundation.

## Foundations

| Token or behavior | Product standard |
| --- | --- |
| Brand | Navy #101C34 for workforce navigation, blue #164FC8 for light-mode primary actions, and the original TaskService wordmark. Tenant branding uses the configured company logo and accent where available. |
| Light surfaces | Canvas #F3F5F9, panel #FFFFFF, raised #F9FBFE, subdued #EAF0F7. Primary text #14213A, secondary text #3A4B64. |
| Dark surfaces | Canvas #0C1421, panel #131E31, raised #19273E, subdued #202F47. Primary text #EFF4FC, secondary text #CAD7EB. |
| Status | Blue for information, green for success, amber for attention and red for errors. Pair the tone with a short label, and use an icon when it helps locate an action. |
| Typography | Self-hosted Inter variable, with system fallback and font swap. Headings use a 26–38 px workspace scale, reading text uses 14–16 px and metadata uses 12–13 px. Use tabular numerals for measures and times. |
| Grid and spacing | Use the 4 px base spacing scale, fluid 14–48 px page gutters, and nested CSS grids with flexible columns. Staff navigation changes at 800 px. Collapse complex tables into labeled rows near 600–650 px. |
| Shapes | 9–12 px on controls and cards, 20 px on editorial or account surfaces. Use a single quiet shadow level for panels. Dialogs use the stronger existing elevation. |
| Input | Target 44 px for interactive controls and 48 px for frequent technician mobile actions. Keep a visible focus outline and explicit names for icon-only controls. Use the existing native dialogs and selectors. |
| Contrast | Use the paired `--ui-*` tokens in `theme-palette.css` and `product-ui.css`. Browser acceptance checks key text against a 4.5:1 minimum in the rendered light and dark interfaces. |
| Motion | Reuse the existing 140–200 ms feedback transitions. Loading indicators keep a stable footprint and reduced motion disables continuous animation. |
| Language | German is the default. Keep labels and accessible names in German and English where a locale control is present. Schedule in Europe/Berlin and display times and numbers in the selected locale. |

## Patterns and components

| Pattern | Canonical implementation |
| --- | --- |
| Staff shell, navigation and breadcrumb | `Workspace` in `PortalApp.tsx` uses role and feature gates from `workspaceAccess.ts`. Preserve the same routes for deep links. |
| Customer shell and mobile navigation | `CustomerHeader`, `CustomerNav` and `CustomerHome` in `CustomerPortal.tsx`. |
| Page headings, metrics and system feedback | `PageHeading`, `MetricStrip`, `LoadingState` and `ErrorState` in `ProductUI.tsx`. A metric needs a data source and the visible scope when it describes a loaded page. |
| Filters and tables | Native form labels, semantic column headings, tabular dates and status cues. Follow the platform directory and request inbox patterns. Use existing cursor pagination. |
| Dialogs, tabs and contextual actions | Preserve native dialog focus restoration, role-gated request tabs and existing save semantics. Use `SearchableSelect` and `WorkspaceSearch` for their established keyboard controls. |
| Timeline, activity and messages | Use the existing request history, audit activity and customer or company conversation views. Preserve their server-defined visibility. |
| Documents | Use the existing authorized PDF preview and download actions. Allow document status and processing failures to surface to the role that can act. |
| Loading, empty and error states | Use `LoadingState`, the existing empty panel/action patterns, and `SystemPage` for unavailable or missing pages. Use a status or alert announcement as appropriate. |

## Visual acceptance

Review 1920×1080, 1440×900, 1280×800, 1024×768, 768×1024, 390×844, and 360×800. Compare width, touch controls, tab order, focus, load and empty states, and document access in both themes. Browser fixture captures and hosted captures are recorded in [the redesign checkpoint](PRODUCT_DESIGN_PROGRESS.md). See [visual-regression.md](visual-regression.md) and [the acceptance matrix](RELEASE_ACCEPTANCE_MATRIX.md) for prior evidence.
