"""Capture the verified synthetic Stage 2 workflows using real portal sessions."""
import os
from pathlib import Path
from urllib.parse import quote, urlsplit

from playwright.sync_api import expect, sync_playwright

from product_design_matrix import capture_matrix

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert urlsplit(origin).hostname == "127.0.0.1" and origin.startswith("https://")
slug = os.environ["TASKSERVICE_STAGE_TWO_SLUG"]
site = f"{origin}/unternehmen/{slug}"
output = Path(os.environ["TASKSERVICE_BROWSER_OUTPUT"])
output.mkdir(parents=True, exist_ok=True)
password = os.environ["TASKSERVICE_ERP_CUSTOMER_PASSWORD"]


def login(page, email, destination, workforce=False):
    mode = "&mode=workforce" if workforce else ""
    page.goto(origin + "/anmelden?returnTo=" + quote(destination, safe="") + mode)
    page.get_by_label("E-Mail-Adresse").fill(email)
    page.get_by_label("Passwort", exact=True).fill(password)
    page.get_by_role("button", name="Anmelden", exact=True).click()
    expect(page).to_have_url(origin + destination)


def screenshot(page, name):
    assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth"), name
    page.screenshot(path=output / f"erp-stage-two-{name}.png", animations="disabled")


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    desktop = dict(viewport={"width": 1440, "height": 1024}, ignore_https_errors=True)
    customer = browser.new_page(**desktop, accept_downloads=True)
    login(customer, os.environ["TASKSERVICE_STAGE_TWO_CUSTOMER"], f"/unternehmen/{slug}/konto")
    documents = customer.get_by_role("region", name="ERP-Dokumente")
    expect(documents.get_by_text("Rechnung 2026-0042", exact=True)).to_be_visible()
    expect(documents.get_by_text("Serviceinformationen zur Anlage", exact=True)).to_be_visible()
    with customer.expect_download() as downloading:
        documents.get_by_role("link", name="PDF herunterladen").first.click()
    assert downloading.value.path().read_bytes().startswith(b"%PDF-")
    documents.scroll_into_view_if_needed()
    screenshot(customer, "documents")
    capture_matrix(customer, output, "erp-customer-account")

    company = browser.new_page(**desktop)
    login(company, os.environ["TASKSERVICE_STAGE_TWO_ADMIN"], f"/unternehmen/{slug}/betrieb", workforce=True)
    company.get_by_role("link", name="Funktionsrichtlinien", exact=True).click()
    settings = company.get_by_role("region", name="Sichtbarkeit und Registrierung")
    expect(settings.get_by_role("checkbox", name="ERP-Dokumente live freigeben")).to_be_checked()
    expect(settings.get_by_role("checkbox", name="Rechnungen", exact=True)).to_be_checked()
    expect(settings.get_by_role("checkbox", name="Angebote", exact=True)).not_to_be_checked()
    queue = company.get_by_role("region", name="Registrierungsfreigaben")
    expect(queue.get_by_text("Lena Beispiel · Muster Servicekunden", exact=True)).to_be_visible()
    settings.scroll_into_view_if_needed()
    screenshot(company, "company-policy")
    queue.get_by_role("button", name="Ablehnen", exact=True).click()
    expect(queue.get_by_text("Anfrage abgelehnt.", exact=True)).to_be_visible()

    mobile = browser.new_page(viewport={"width": 414, "height": 850}, is_mobile=True, has_touch=True, ignore_https_errors=True)
    mobile.goto(site + "/konto")
    mobile.get_by_role("link", name="Zugang als Bestandskunde beantragen", exact=True).click()
    expect(mobile.get_by_role("heading", name="Zugang als Bestandskunde beantragen")).to_be_visible()
    expect(mobile.get_by_label("Kundennummer")).to_be_visible()
    expect(mobile.get_by_label("E-Mail-Adresse")).to_be_visible()
    screenshot(mobile, "registration")
    capture_matrix(mobile, output, "erp-customer-registration")

print("ERP Stage 2 browser passed (three screenshots)")
