"""Verify the connector's resulting admin and customer views with native sessions."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
if not origin.startswith("https://127.0.0.1:"):
    raise ValueError("The ERP browser acceptance requires the loopback test server.")
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)
slug = os.environ["ERP_BROWSER_TENANT"]
request_id = os.environ["ERP_BROWSER_REQUEST"]


def sign_in(page, email, workforce=False):
    headers = {"X-TaskService-Session": "workforce"} if workforce else {}
    session = page.request.get(origin + "/api/v1/session", headers=headers).json()
    response = page.request.post(origin + "/api/v1/auth/login", headers={
        **headers, "Origin": origin, "X-CSRF-Token": session["csrfToken"]},
        data={"email": email, "password": os.environ["ERP_BROWSER_PASSWORD"], "workforce": workforce})
    assert response.status == 204, f"Synthetic portal sign-in returned {response.status}"


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    options = dict(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True)
    admin = browser.new_page(**options)
    sign_in(admin, os.environ["ERP_BROWSER_ADMIN_EMAIL"], workforce=True)
    admin.goto(origin + f"/unternehmen/{slug}/betrieb#integrations", wait_until="domcontentloaded")
    panel = admin.get_by_role("region", name="ERP-Synchronisierung")
    for label, count in (("Kunden", "1"), ("Kontakte", "1"), ("Offene Übertragungen", "0"),
                         ("Bestätigte Übertragungen", "1"), ("Fehlgeschlagene Vorgänge", "1")):
        counter = panel.locator("dl > div").filter(has=admin.get_by_text(label, exact=True))
        expect(counter.locator("dd")).to_have_text(count)
    expect(panel.get_by_text("erp_stale_update", exact=False)).to_be_visible()
    panel.screenshot(path=output / "erp-synchronization-status.png")

    customer = browser.new_page(**options)
    sign_in(customer, os.environ["ERP_BROWSER_CUSTOMER_EMAIL"])
    customer.goto(origin + f"/unternehmen/{slug}/anfragen/{request_id}?ansicht=konto", wait_until="domcontentloaded")
    expect(customer.get_by_role("heading", name="Synthetische Serviceanfrage")).to_be_visible()
    expect(customer.get_by_text("In Arbeit", exact=True).first).to_be_visible()
    customer.get_by_role("tab", name="Nachrichten", exact=True).click()
    expect(customer.get_by_text(os.environ["ERP_BROWSER_REPLY"], exact=True)).to_have_count(1)
    expect(customer.get_by_role("tab", name="Interne Notizen", exact=True)).to_have_count(0)
    customer.locator(".request-workspace").screenshot(path=output / "erp-customer-visible-response.png")
    browser.close()

print("Synthetic ERP connector, integration status and customer response passed.")
