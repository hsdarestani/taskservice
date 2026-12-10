"""Capture the customer invitation, scoped account and ERP launch with native sessions."""
import os
from pathlib import Path
from urllib.parse import urlparse

from playwright.sync_api import expect, sync_playwright

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert origin.startswith("https://127.0.0.1:")
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)
slug = os.environ["ERP_ONBOARDING_TENANT"]
sibling = os.environ["ERP_ONBOARDING_SIBLING"]


def fixture_link(key):
    parsed = urlparse(os.environ[key])
    assert f"{parsed.scheme}://{parsed.netloc}" == origin
    return parsed.geturl()


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    options = dict(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True)
    invite = browser.new_page(**options)
    invite.goto(fixture_link("ERP_ONBOARDING_INVITE"), wait_until="domcontentloaded")
    invite.get_by_label("Passwort für ein neues Kundenkonto").fill(os.environ["ERP_ONBOARDING_PASSWORD"])
    invite.get_by_role("button", name="Einladung annehmen").click()
    expect(invite.get_by_text("Einladung angenommen.", exact=True)).to_be_visible()
    invite.get_by_role("region", name="Kundeneinladung annehmen").screenshot(path=output / "erp-customer-invitation-accepted.png")

    customer = browser.new_page(**options)
    session = customer.request.get(origin + "/api/v1/session").json()
    login = customer.request.post(origin + "/api/v1/auth/login", headers={"Origin": origin, "X-CSRF-Token": session["csrfToken"]},
                                  data={"email": os.environ["ERP_ONBOARDING_EMAIL"], "password": os.environ["ERP_ONBOARDING_PASSWORD"]})
    assert login.status == 204, f"Synthetic portal sign-in returned {login.status}"
    customer.goto(origin + f"/unternehmen/{slug}/konto", wait_until="domcontentloaded")
    expect(customer.get_by_text("Synthetische Kundenanfrage", exact=True)).to_be_visible()
    switcher = customer.get_by_label("Serviceportal wechseln")
    expect(switcher).to_have_value(slug)
    expect(switcher.get_by_role("option")).to_have_count(2)
    customer.locator("main").screenshot(path=output / "erp-customer-authorized-access.png")
    switcher.select_option(sibling)
    expect(customer).to_have_url(origin + f"/unternehmen/{sibling}/konto")
    expect(customer.get_by_text("Synthetische Kundenanfrage", exact=True)).to_have_count(0)

    staff = browser.new_page(**options)
    staff.goto(fixture_link("ERP_ONBOARDING_LAUNCH"), wait_until="domcontentloaded")
    staff.get_by_role("button", name="ERP-Zugang bestätigen").click()
    expect(staff.get_by_text("ERP-Zugang bestätigt.", exact=True)).to_be_visible()
    staff.get_by_role("region", name="ERP-Arbeitsbereich öffnen").screenshot(path=output / "erp-administrator-launch.png")
    staff.get_by_role("link", name="Zum Arbeitsbereich").click()
    expect(staff.get_by_role("navigation", name="Arbeitsbereiche")).to_be_visible()
    browser.close()

print("Synthetic ERP onboarding and three native portal views passed.")
