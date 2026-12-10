"""Exercise both editions using the disposable PostgreSQL browser fixture."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
if not origin.startswith("https://127.0.0.1:"):
    raise ValueError("The edition browser acceptance requires the loopback test server.")
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)

with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    options = dict(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True)
    operator = browser.new_page(extra_http_headers={"X-Test-Subject": "platform-admin", "X-Test-Mfa": "1"}, **options)
    operator.goto(origin + "/plattform#companies", wait_until="domcontentloaded")
    operator.get_by_text("ERP Fixture", exact=True).click()
    operator.get_by_role("link", name="ERP-Integration", exact=True).click()
    panel = operator.get_by_role("region", name="Edition und ERP-Konfiguration")
    expect(panel.get_by_label("Unternehmensedition")).to_have_value("erp")
    expect(panel.get_by_text("fixture-installation", exact=True)).to_be_visible()
    expect(panel.get_by_text("001", exact=True)).to_be_visible()
    panel.get_by_text("Wirksame Funktionsrichtlinien", exact=True).click()
    dispatch = panel.get_by_role("listitem").filter(has_text="Einsatzkalender")
    expect(dispatch.get_by_text("Inaktiv", exact=True)).to_be_visible()
    panel.screenshot(path=output / "platform-edition-configuration.png")

    company = browser.new_page(extra_http_headers={"X-Test-Subject": "admin-a", "X-Test-Mfa": "1"}, **options)
    for slug, title, enabled in (("lab", "Standalone Edition", True), ("erp-lab", "ERP Edition", False)):
        company.goto(origin + f"/unternehmen/{slug}/betrieb#edition", wait_until="domcontentloaded")
        panel = company.get_by_role("region", name="Edition und ERP-Konfiguration")
        expect(panel.get_by_text(title, exact=True)).to_be_visible()
        menu = company.get_by_role("navigation", name="Arbeitsbereiche")
        expect(menu.get_by_role("link", name="Disposition", exact=True)).to_have_count(int(enabled))
        expect(menu.get_by_role("link", name="Techniker", exact=True)).to_have_count(int(enabled))
        dispatch = panel.get_by_role("listitem").filter(has_text="Einsatzkalender")
        expect(dispatch.get_by_text("Aktiv" if enabled else "Inaktiv", exact=True)).to_be_visible()
        assert company.evaluate("document.documentElement.scrollWidth <= innerWidth")
        name = "standalone" if enabled else "erp"
        company.screenshot(path=output / f"company-{name}-edition.png")
    browser.close()
