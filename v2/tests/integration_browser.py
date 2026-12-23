"""Exercise the editable Company mapping workflow against the disposable signed fixture."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
if not origin.startswith("https://127.0.0.1:"):
    raise ValueError("The mapping browser acceptance requires the loopback test server.")
connection = os.environ["TASKSERVICE_MAPPING_CONNECTION"]
external = os.environ["TASKSERVICE_MAPPING_EXTERNAL"]
request = os.environ["TASKSERVICE_MAPPING_REQUEST"]
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)

with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    page = browser.new_page(viewport={"width": 390, "height": 844}, ignore_https_errors=True,
                            extra_http_headers={"X-Test-Subject": "admin-a", "X-Test-Mfa": "1"})
    page.goto(origin + "/unternehmen/lab/betrieb#integrations", wait_until="domcontentloaded")
    panel = page.get_by_role("region", name="Externe Vorgangszuordnungen")
    panel.get_by_role("combobox", name="Verbindung", exact=True).select_option(connection)
    panel.get_by_label("Externe ID (UUID)").fill(external)
    panel.get_by_label("Vorgänge suchen").fill("Synthetic integration mapping acceptance")
    panel.get_by_role("button", name="Suchen", exact=True).click()
    picker = panel.get_by_role("combobox", name="Interner Vorgang", exact=True)
    picker.fill("Synthetic integration mapping acceptance")
    expect(panel.get_by_role("option", name="Synthetic integration mapping acceptance", exact=True)).to_be_visible()
    picker.press("Enter")
    page.once("dialog", lambda confirmation: confirmation.accept())
    with page.expect_response(lambda response: response.url.endswith(f"/mappings/{external}/commands") and
                              response.request.method == "POST") as bound:
        panel.get_by_role("button", name="Zuordnung speichern", exact=True).click()
    assert bound.value.status == 201
    mapping = panel.get_by_role("listitem").filter(has_text=external)
    expect(mapping.get_by_text("fixture.status.changed · Revision 4", exact=False)).to_be_visible()
    expect(mapping.get_by_role("link", name="Vorgang öffnen")).to_have_attribute("href", f"/unternehmen/lab/betrieb/anfragen/{request}")
    expect(panel.get_by_text("deliberatelyPrivate", exact=False)).to_have_count(0)
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    page.screenshot(path=output / "company-editable-integration-390.png")
    mapping.get_by_role("link", name="Vorgang öffnen").click()
    expect(page.get_by_role("heading", name="Synthetic integration mapping acceptance", exact=True)).to_be_visible()
    page.go_back(wait_until="domcontentloaded")
    panel.get_by_role("combobox", name="Verbindung", exact=True).select_option(connection)
    page.once("dialog", lambda confirmation: confirmation.accept())
    with page.expect_response(lambda response: response.url.endswith(f"/mappings/{external}/commands") and
                              response.request.method == "POST") as retired:
        mapping.get_by_role("button", name="Stilllegen", exact=True).click()
    assert retired.value.status == 200
    expect(mapping.get_by_text("Stillgelegt", exact=True)).to_be_visible()
    expect(mapping.get_by_text("fixture.status.changed · Revision 4", exact=False)).to_be_visible()
    expect(mapping.get_by_role("button", name="Stilllegen", exact=True)).to_have_count(0)
    browser.close()
