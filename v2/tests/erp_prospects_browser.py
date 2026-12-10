"""Capture prospect intake, company review, and customer conversion with native sessions."""
import os
from pathlib import Path
from urllib.parse import quote, urlsplit

from playwright.sync_api import expect, sync_playwright

from product_design_matrix import capture_matrix

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert urlsplit(origin).hostname == "127.0.0.1" and origin.startswith("https://")
slug = os.environ["TASKSERVICE_PROSPECT_SLUG"]
site = f"/unternehmen/{slug}"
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
    page.screenshot(path=output / f"erp-prospects-{name}.png", animations="disabled")


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    desktop = dict(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True)
    public = browser.new_page(viewport={"width": 414, "height": 900}, is_mobile=True, has_touch=True, ignore_https_errors=True)
    public.goto(origin + site + "?anfrage=neu&service=installation")
    wizard = public.get_by_role("dialog")
    expect(wizard.get_by_text("Interessentenanfrage", exact=True)).to_be_visible()
    wizard.get_by_label("Titel deiner Anfrage").fill("Wartung am neuen Standort")
    screenshot(public, "intake")

    company = browser.new_page(**desktop)
    login(company, os.environ["TASKSERVICE_PROSPECT_ADMIN"], site + "/betrieb", workforce=True)
    company.get_by_role("navigation", name="Arbeitsbereiche").get_by_role("link", name="Anfragen").click()
    company.get_by_label("Herkunft").select_option("prospect")
    company.get_by_label("Interessentenstatus").select_option("review")
    company.get_by_role("link", name="Anfrage zur Prüfung", exact=True).click()
    expect(company).to_have_url(origin + site + "/betrieb/anfragen/" + os.environ["TASKSERVICE_PROSPECT_PENDING"])
    review = company.get_by_role("region", name="Interessentenanfrage", exact=True)
    expect(review.get_by_role("button", name="Annehmen", exact=True)).to_be_visible()
    expect(review.get_by_role("button", name="Als Spam markieren", exact=True)).to_be_visible()
    screenshot(company, "company-review")
    capture_matrix(company, output, "prospect-review")

    customer = browser.new_page(**desktop)
    destination = site + "/anfragen/" + os.environ["TASKSERVICE_PROSPECT_CONVERTED"]
    login(customer, os.environ["TASKSERVICE_PROSPECT_EMAIL"], destination)
    expect(customer.get_by_text("Als ERP-Kunde verknüpft", exact=True)).to_be_visible()
    expect(customer.get_by_role("heading", name="Wartung am neuen Standort")).to_be_visible()
    screenshot(customer, "converted")
    capture_matrix(customer, output, "prospect-converted")

print("ERP prospect browser passed (three screenshots)")
