"""Shared screenshot viewports for the authenticated visual browser fixtures."""
import os

VIEWPORTS = ((1920, 1080), (1440, 900), (1280, 800), (1024, 768),
             (768, 1024), (390, 844), (360, 800))


def capture_matrix(page, output, route):
    """Use a smaller representative matrix in routine CI; capture all sizes on demand."""
    original = page.viewport_size
    appearance = page.get_by_label("Darstellung", exact=True)
    preference = appearance.input_value()
    sizes = VIEWPORTS if os.environ.get("TASKSERVICE_DESIGN_MATRIX") == "full" else ((1440, 900), (390, 844))
    try:
        for mode in ("light", "dark"):
            appearance.select_option(mode)
            for width, height in sizes:
                page.set_viewport_size({"width": width, "height": height})
                page.evaluate("window.scrollTo({top: 0, behavior: 'instant'})")
                assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), (route, mode, width)
                page.screenshot(path=output / f"design-{route}-{mode}-{width}x{height}.png", animations="disabled")
    finally:
        page.set_viewport_size(original)
        appearance.select_option(preference)
        page.evaluate("window.scrollTo({top: 0, behavior: 'instant'})")
