"""Exercise real inspection UI against the disposable test tenant only."""
import os
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from contrast_checks import assert_contrast

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert origin.startswith("https://127.0.0.1:")
request_id = os.environ["TASKSERVICE_BROWSER_REQUEST"]
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)

with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"),
        args=["--no-sandbox", "--ignore-certificate-errors"])

    def open_as(subject, portal, mobile=False):
        context = browser.new_context(viewport={"width": 390 if mobile else 1366, "height": 900},
            ignore_https_errors=True, extra_http_headers={"X-Test-Subject": subject, "X-Test-Mfa": "1"})
        page = context.new_page()
        page.goto(f"{origin}/unternehmen/lab/{portal}/anfragen/{request_id}", wait_until="domcontentloaded")
        if mobile:
            page.get_by_role("combobox", name="Bereich des Servicevorgangs").select_option("inspection")
        else:
            page.get_by_role("tab", name="Elektroprüfung", exact=True).click()
        panel = page.locator(".inspection-panel")
        expect(panel.get_by_role("heading", name="Elektroprüfung")).to_be_visible()
        return context, page, panel

    admin, page, panel = open_as("admin-a", "betrieb")
    panel.get_by_label("Anlage suchen").fill("Inspection QA asset")
    panel.get_by_label("Anlage", exact=True).select_option(label="Inspection QA asset · TEST-015")
    panel.get_by_label("Prüfart").select_option("periodic")
    panel.get_by_role("button", name="Prüfung anlegen").click()
    expect(panel.get_by_label("Messgerät", exact=True)).to_be_visible()
    admin.close()

    tech, page, panel = open_as("tech-a", "technik", mobile=True)
    page.get_by_role("combobox", name="Darstellung").select_option("dark")
    expect(page.locator("html")).to_have_attribute("data-theme", "dark")
    page.get_by_role("combobox", name="Sprache").select_option("en")
    expect(panel.get_by_role("heading", name="Electrical inspection")).to_be_visible()
    panel.get_by_label("Inspection basis / applicable requirements").fill("Synthetic browser test")
    panel.get_by_label("Test instrument", exact=True).fill("QA instrument")
    panel.get_by_label("Instrument identifier / serial number").fill("QA-015")
    panel.get_by_role("button", name="Add measurement").click()
    panel.get_by_label("Quantity / measurement point").fill("Synthetic quantity")
    panel.get_by_label("Measured value").fill("1.25")
    panel.get_by_label("Unit", exact=True).fill("V")
    panel.get_by_label("Professional assessment and test conditions").fill("Synthetic observation")
    panel.get_by_label("Assessment by the inspecting person").select_option("fail")
    panel.get_by_label("Defects and findings").fill("Synthetic defect")
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    assert_contrast(page, [".inspection-panel h2", ".inspection-panel h3", ".inspection-panel label", ".inspection-panel input", ".inspection-panel textarea", ".inspection-panel select", ".inspection-panel button.primary"])
    page.screenshot(path=output / "inspection-dark-mobile.png")
    panel.get_by_role("button", name="Submit for review").click()
    expect(panel.get_by_role("button", name="Submit for review")).to_have_count(0)
    expect(panel.get_by_label("Assessment by the inspecting person")).to_be_disabled()
    expect(panel.get_by_role("button", name="Approve documentation")).to_have_count(0)
    tech.close()

    reviewer, page, panel = open_as("report-reviewer", "betrieb")
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_have_value("fail")
    panel.get_by_label("Begründung der Prüfentscheidung").fill("Synthetic independent review")
    page.once("dialog", lambda dialog: dialog.accept())
    panel.get_by_role("button", name="Dokumentation freigeben").click()
    expect(panel.get_by_text("Dokumentation geprüft", exact=False).first).to_be_visible()
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_have_value("fail")
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_be_disabled()
    assert_contrast(page, [".inspection-panel h2", ".inspection-panel h3", ".inspection-panel label"])
    page.screenshot(path=output / "inspection-reviewed-desktop.png")
    reviewer.close()

    tech, page, panel = open_as("tech-a", "technik", mobile=True)
    panel.get_by_label("Durchgeführte Maßnahmen und Nachweise").fill("Synthetic correction evidence")
    panel.get_by_role("button", name="Maßnahmen dokumentieren").click()
    expect(panel.get_by_role("heading", name="Mängelbeseitigung · Maßnahmen dokumentiert")).to_be_visible()
    tech.close()

    reviewer, page, panel = open_as("report-reviewer", "betrieb")
    panel.get_by_label("Begründung der Prüfentscheidung").fill("Synthetic review of corrective documentation")
    page.once("dialog", lambda dialog: dialog.accept())
    panel.get_by_role("button", name="Maßnahmen geprüft", exact=True).click()
    expect(panel.get_by_role("heading", name="Mängelbeseitigung · Maßnahmen geprüft")).to_be_visible()
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_have_value("fail")
    reviewer.close()
    browser.close()
print("Inspection creation, dark mobile measurement entry and independent review passed.")
