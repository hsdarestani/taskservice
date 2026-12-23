"""One authenticated journey per role for release acceptance."""
import hmac
import os
import re
import time
from pathlib import Path
from urllib.parse import quote, urlsplit

from playwright.sync_api import expect, sync_playwright

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert urlsplit(origin).hostname == "127.0.0.1" and origin.startswith("https://")
slug = os.environ["TASKSERVICE_RELEASE_SLUG"]
site = f"/unternehmen/{slug}"
output = Path(os.environ["TASKSERVICE_BROWSER_OUTPUT"])
output.mkdir(parents=True, exist_ok=True)
password = os.environ["TASKSERVICE_ERP_CUSTOMER_PASSWORD"]


def login(page, email, destination, workforce=False, totp=None):
    mode = "&mode=workforce" if workforce else ""
    page.goto(origin + "/anmelden?returnTo=" + quote(destination, safe="") + mode)
    page.get_by_label("E-Mail-Adresse").fill(email)
    page.get_by_label("Passwort", exact=True).fill(password)
    if totp:
        digest = hmac.digest(bytes.fromhex(totp), (int(time.time()) // 30).to_bytes(8, "big"), "sha1")
        offset = digest[-1] & 15
        value = (int.from_bytes(digest[offset:offset+4], "big") & 0x7fffffff) % 1000000
        page.get_by_label(re.compile("Code aus der Authenticator-App")).fill(f"{value:06d}")
    page.get_by_role("button", name="Anmelden", exact=True).click()
    expect(page).to_have_url(origin + destination)


def screenshot(page, name):
    assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth"), name
    page.screenshot(path=output / f"erp-release-{name}.png", animations="disabled")


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    desktop = dict(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True)
    mobile = dict(viewport={"width": 414, "height": 900}, is_mobile=True, has_touch=True, ignore_https_errors=True)

    platform = browser.new_page(**desktop)
    login(platform, os.environ["TASKSERVICE_RELEASE_PLATFORM"], "/plattform", True, os.environ["TASKSERVICE_RELEASE_TOTP"])
    platform.get_by_role("navigation", name="Arbeitsbereiche").get_by_role("link", name="ERP-Verbindungen", exact=True).click()
    registration = platform.get_by_role("region", name="ERP-Registrierung")
    registration.get_by_label("ERP-Unternehmen").select_option(os.environ["TASKSERVICE_RELEASE_COMPANY"])
    expect(registration.get_by_text("Registriert", exact=True)).to_be_visible()
    expect(registration.get_by_text("Letzter erfolgreicher ERP-Abgleich", exact=True)).to_be_visible()
    registration.scroll_into_view_if_needed()
    screenshot(platform, "platform")

    company = browser.new_page(**desktop)
    login(company, os.environ["TASKSERVICE_STAGE_TWO_ADMIN"], site + "/betrieb", True)
    menu = company.get_by_role("navigation", name="Arbeitsbereiche")
    expect(menu.get_by_role("link", name="ERP-Verbindung")).to_be_visible()
    expect(menu.get_by_role("link", name="Disposition", exact=True)).to_have_count(0)
    menu.get_by_role("link", name="Anfragen").click()
    company.get_by_label("Herkunft").select_option("prospect")
    expect(company.get_by_role("table").get_by_text("Als ERP-Kunde verknüpft", exact=False).first).to_be_visible()
    screenshot(company, "company")

    customer = browser.new_page(**mobile)
    login(customer, os.environ["TASKSERVICE_RELEASE_INVITED"], site + "/konto")
    expect(customer.get_by_text("Wartung am neuen Anlagenstandort", exact=True)).to_be_visible()
    documents = customer.get_by_role("region", name="ERP-Dokumente")
    expect(documents.get_by_text("Rechnung zur Wartung", exact=True)).to_be_visible()
    documents.scroll_into_view_if_needed()
    screenshot(customer, "customer")

    prospect = browser.new_page(**mobile)
    login(prospect, os.environ["TASKSERVICE_RELEASE_PENDING_EMAIL"], site + "/anfragen/" + os.environ["TASKSERVICE_RELEASE_PENDING"])
    expect(prospect.get_by_role("heading", name="Anfrage zur Prüfung", exact=True)).to_be_visible()
    expect(prospect.get_by_text("Zur Prüfung", exact=True)).to_be_visible()
    assert prospect.request.get(origin + f"/api/v1/tenants/{slug}/erp-documents").status == 404
    screenshot(prospect, "prospect")

    standalone = browser.new_page(**desktop)
    login(standalone, os.environ["TASKSERVICE_RELEASE_STANDALONE"], "/unternehmen/lab/betrieb", True)
    standalone_menu = standalone.get_by_role("navigation", name="Arbeitsbereiche")
    expect(standalone_menu.get_by_role("link", name="Disposition", exact=True)).to_be_visible()
    expect(standalone_menu.get_by_role("link", name="ERP-Verbindung")).to_have_count(0)
    screenshot(standalone, "standalone")

print("Release browser acceptance passed for five authenticated roles.")
