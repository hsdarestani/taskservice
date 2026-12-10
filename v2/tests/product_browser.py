"""Responsive product-site acceptance; local-only visual fixture mode is not server acceptance."""
import os
import re
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from contrast_checks import assert_contrast
from product_design_matrix import VIEWPORTS


def verify_product_home(browser, origin, tenant, output, visual_fixture=False):
    for width, height in VIEWPORTS:
        page = browser.new_page(viewport={"width": width, "height": height}, ignore_https_errors=True)

        def demo_metadata(route):
            if visual_fixture:
                route.fulfill(json={"demo": True, "demoTenant": tenant, "signedIn": False, "csrfToken": "local-visual-only"})
                return
            response = route.fetch()
            body = response.json()
            body.update({"demo": True, "demoTenant": tenant})
            route.fulfill(response=response, json=body)

        page.route("**/api/v1/session", demo_metadata)
        response = page.goto(origin + "/", wait_until="domcontentloaded")
        assert response and response.ok and page.url.rstrip("/") == origin.rstrip("/")
        expect(page.get_by_role("heading", level=1)).to_contain_text("Elektroservice.")
        expect(page.locator(".product-demo-links a")).to_have_count(4)
        expect(page.locator(".product-role-grid article")).to_have_count(4)
        assert page.title().startswith("TaskService · Digitale")
        assert page.locator("meta[name=description]").get_attribute("content")
        page.evaluate("""async () => { await Promise.all([...document.images].map(img => {img.loading='eager'; return img.decode();})); }""")
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
        assert_contrast(page, [".product-hero h1", ".product-hero h1 em", ".product-intro", ".product-actions .primary", ".product-secondary", ".product-section-heading>p", ".product-role p", ".product-capabilities p", ".product-demo p:not(.product-kicker)"])
        page.screenshot(path=output / f"product-home-{width}.png", full_page=True, animations="disabled")
        page.keyboard.press("Tab")
        expect(page.get_by_role("link", name="Zum Inhalt")).to_be_focused()
        page.keyboard.press("Enter")
        expect(page.locator("#inhalt")).to_be_focused()
        page.get_by_role("button", name="Technik", exact=True).click()
        expect(page.locator(".product-screen img")).to_have_attribute("src", re.compile(r"^/assets/technician-[\w-]+\.webp$"))
        expect(page.get_by_role("button", name="Technik", exact=True)).to_have_attribute("aria-pressed", "true")
        if width in (390, 1440):
            page.get_by_role("combobox", name="Sprache").select_option("en")
            expect(page.get_by_role("heading", level=1)).to_contain_text("Electrical service.")
            page.get_by_role("combobox", name="Appearance").select_option("dark")
            page.emulate_media(reduced_motion="reduce")
            expect(page.locator("html")).to_have_attribute("data-theme", "dark")
            assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
            assert_contrast(page, [".product-hero h1", ".product-hero h1 em", ".product-intro", ".product-section-heading>p", ".product-role p"])
            page.screenshot(path=output / f"product-home-dark-en-{width}.png", full_page=True, animations="disabled")
        elif os.environ.get("TASKSERVICE_DESIGN_MATRIX") == "full":
            page.get_by_role("combobox", name="Darstellung").select_option("dark")
            expect(page.locator("html")).to_have_attribute("data-theme", "dark")
            assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
            assert_contrast(page, [".product-hero h1", ".product-hero h1 em", ".product-intro", ".product-section-heading>p", ".product-role p"])
            page.screenshot(path=output / f"product-home-dark-{width}.png", full_page=True, animations="disabled")
        page.close()


if __name__ == "__main__":
    origin = os.environ.get("TASKSERVICE_PRODUCT_VISUAL_ORIGIN", "http://127.0.0.1:4174")
    if not origin.startswith("http://127.0.0.1:"):
        raise ValueError("Visual fixture mode runs only on localhost.")
    output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "/tmp/taskservice-product-visual"))
    output.mkdir(parents=True, exist_ok=True)
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM", "/usr/bin/chromium"), args=["--no-sandbox"])
        verify_product_home(browser, origin, "demo", output, visual_fixture=True)
        browser.close()
