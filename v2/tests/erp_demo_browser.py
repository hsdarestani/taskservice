"""Exercise the synthetic ERP portal with actual customer, ERP admin and platform sessions."""
import base64
import hmac
import re
import os
import time
from pathlib import Path
from urllib.parse import quote, urlsplit
from uuid import uuid4

from playwright.sync_api import expect, sync_playwright

from product_design_matrix import capture_matrix

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert urlsplit(origin).hostname == "127.0.0.1" and origin.startswith("https://")
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)
slug = os.environ["ERP_ONBOARDING_TENANT"]
sibling = os.environ["ERP_ONBOARDING_SIBLING"]
site = f"{origin}/unternehmen/{slug}"
portal = f"{origin}/api/v1/tenants/{slug}"
password = os.environ["ERP_ONBOARDING_PASSWORD"]
token = os.environ["ERP_DEMO_ACCESS_TOKEN"]
exchange = origin + "/api/erp/v1/tenants/" + os.environ["ERP_DEMO_TENANT_ID"]
customer_reply = "Wir haben Ihre Anfrage übernommen. Die nächsten Schritte finden Sie hier im Serviceportal."
logo = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAACQAAAAkCAIAAABuYg/PAAAAm0lEQVR42mMUi01joBdgYqAjGLVs1LJRy0YtIx+wUG"
    "7EtPYyTMGsyi4Clr1cNBPCEI9Lx2U0MWpI89nLRTOxmgW3iUivEBtnmObisYn8BAL3E7LplIQeAZ+h2UcVm/ClRvG4"
    "dJJswkyTmLGIL58hm06hn4jKZxD/4bcJ0wdYcx5RJQhV/ETbEmTgy0bG0XbjqGWjlo1aNmoZBgAA3qk14dfDq8UAAA"
    "AASUVORK5CYII="
)
photo = Path(__file__).resolve().parents[1] / "web/public/services/electric.webp"


def login(page, email, destination, totp=None, use_ui=True):
    mode = "&mode=workforce" if totp else ""
    if not use_ui:
        session = page.request.get(origin + "/api/v1/session").json()
        result = page.request.post(origin + "/api/v1/auth/login",
                                   headers={"Origin": origin, "X-CSRF-Token": session["csrfToken"]},
                                   data={"email": email, "password": password})
        assert result.status == 204
        page.goto(origin + destination)
        return
    page.goto(origin + "/anmelden?returnTo=" + quote(destination, safe="") + mode)
    page.get_by_label("E-Mail-Adresse").fill(email)
    page.get_by_label("Passwort", exact=True).fill(password)
    if totp:
        digest = hmac.digest(bytes.fromhex(totp), (int(time.time()) // 30).to_bytes(8, "big"), "sha1")
        offset = digest[-1] & 15
        code = (int.from_bytes(digest[offset:offset+4], "big") & 0x7fffffff) % 1000000
        page.get_by_label(re.compile("Code aus der Authenticator-App")).fill(f"{code:06d}")
    page.get_by_role("button", name="Anmelden", exact=True).click()
    expect(page).to_have_url(origin + destination)


def machine(page, path, body, expected=200):
    response = page.request.post(exchange + path, headers={"Authorization": "Bearer " + token}, data=body)
    assert response.status == expected, f"ERP exchange returned {response.status} for {path}"
    return response.json()


def screenshot(page, name):
    assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth"), name
    page.screenshot(path=output / f"erp-demo-{name}.png", animations="disabled")


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    desktop = dict(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True)
    company = browser.new_page(**desktop)
    launch = os.environ["ERP_ONBOARDING_LAUNCH"]
    assert launch.startswith(site + "/erp-start/")
    company.goto(launch)
    company.get_by_role("button", name="ERP-Zugang bestätigen").click()
    company.get_by_role("link", name="Zum Arbeitsbereich").click()
    menu = company.get_by_role("navigation", name="Arbeitsbereiche")
    expect(menu).to_be_visible()
    for hidden in ["Disposition", "Techniker", "Prüfplanung"]:
        expect(menu.get_by_role("link", name=hidden, exact=True)).to_have_count(0)
    menu.get_by_role("link", name="Portalgestaltung").click()
    company.get_by_label("Anzeigename").fill("Muster Service")
    company.get_by_label("Überschrift auf Deutsch").fill("Wie können wir dir helfen?")
    company.get_by_label("Einleitung auf Deutsch").fill(
        "Sende eine Anfrage an Muster Service und verfolge den Stand in deinem Kundenkonto. Dieses Portal ist eine Demo mit Testdaten."
    )
    company.get_by_label("Überschrift auf Englisch").fill("How can we help?")
    company.get_by_label("Einleitung auf Englisch").fill("This is a demo portal. Send a sample request and follow its status in your account.")
    company.get_by_label("Akzentfarbe").fill("#165d66")
    topics = company.locator(".erp-topic-list li")
    expect(topics).to_have_count(4)
    for index, (de, en) in enumerate([
        ("Wartung und Service", "Maintenance and service"), ("Störung melden", "Report a fault"),
        ("Fragen zur Anlage", "Equipment questions"), ("Allgemeine Anfrage", "General request")
    ]):
        topics.nth(index).get_by_label("Kategorie auf Deutsch").fill(de)
        topics.nth(index).get_by_label("Kategorie auf Englisch").fill(en)
    company.get_by_role("button", name="Kategorie hinzufügen").click()
    topics.last.get_by_label("Kategorie auf Deutsch").fill("Technische Rückfrage")
    topics.last.get_by_label("Kategorie auf Englisch").fill("Technical question")
    company.get_by_role("button", name="Speichern", exact=True).click()
    expect(company.get_by_text("Portaleinstellungen gespeichert.")).to_be_visible()
    company.get_by_role("button", name="Firmenlogo", exact=True).set_input_files({"name": "muster-logo.png", "mimeType": "image/png", "buffer": logo})
    company.get_by_role("button", name="Logo veröffentlichen").click()
    expect(company.get_by_text("Firmenlogo veröffentlicht.")).to_be_visible()
    menu.get_by_role("link", name="ERP-Verbindung").click()
    expect(company.get_by_role("heading", name="ERP-Synchronisierung")).to_be_visible()
    expect(company.get_by_text("Bestätigte Übertragungen", exact=True)).to_be_visible()
    menu.get_by_role("link", name="Funktionsrichtlinien").click()
    expect(company.get_by_role("heading", name="Verfügbare Portalfunktionen")).to_be_visible()
    menu.get_by_role("link", name="Kunden und Kontakte").click()
    expect(company.get_by_text("Synthetic Organization", exact=False).first).to_be_visible()

    anonymous = browser.new_page(**desktop)
    expect_logo = anonymous.request.get(portal).json()
    assert expect_logo["name"] == "Muster Service · ERP-Demo" and expect_logo["portalAppearance"]["name"] == "Muster Service"
    assert anonymous.request.get(f"{portal}/brand/erp-logo/{expect_logo['erpLogoId']}").body() == logo
    assert anonymous.request.get(f"{origin}/api/v1/tenants/{sibling}/brand/erp-logo/{expect_logo['erpLogoId']}").status == 404
    assert anonymous.request.get(f"{portal}/erp-portal").status == 403
    assert anonymous.request.get(f"{origin}/api/v1/tenants/demo/erp-portal").status == 404

    customer = browser.new_page(**desktop)
    login(customer, os.environ["ERP_ONBOARDING_EMAIL"], f"/unternehmen/{slug}")
    expect(customer.get_by_role("heading", name="Wie können wir dir helfen?")).to_be_visible()
    expect(customer.get_by_role("button", name="Wartung und Service")).to_be_visible()
    screenshot(customer, "customer-desktop")
    capture_matrix(customer, output, "erp-service-portal")
    customer.get_by_role("button", name="Technische Rückfrage").click()
    dialog = customer.get_by_role("dialog")
    title = "Rückfrage zur Wartung der Musteranlage"
    dialog.get_by_label("Titel deiner Anfrage").fill(title)
    dialog.get_by_role("button", name="Weiter").click()
    dialog.get_by_label("Dein Anliegen").fill("Wir möchten einen Hinweis an der Musteranlage gemeinsam mit dem Serviceteam prüfen.")
    dialog.get_by_label("Fotos auswählen").set_input_files(photo)
    dialog.get_by_role("button", name="Weiter").click()
    dialog.get_by_label("Vor- und Nachname").fill("Musterkontakt")
    dialog.get_by_label("Telefonnummer").fill("+49 0000 12345")
    dialog.get_by_role("checkbox").check()
    with customer.expect_response(lambda response: response.url == portal + "/requests" and response.request.method == "POST") as submitted:
        dialog.get_by_role("button", name="Anfrage absenden").click()
    assert submitted.value.status == 201
    request_id = submitted.value.json()["id"]
    request_path = "/requests/" + request_id
    expect(dialog.get_by_text("Deine Anfrage ist eingegangen.")).to_be_visible()

    delivery = next(row for row in machine(company, "/requests/pull", {"limit": 10})["items"] if row["id"] == request_id)
    ack = {"leaseId": delivery["leaseId"], "externalReference": "ERP-DEMO-UI-0002"}
    assert machine(company, request_path + "/acknowledge", ack) == machine(company, request_path + "/acknowledge", ack)
    update = {"eventId": str(uuid4()), "externalReference": ack["externalReference"], "revision": 1,
              "status": "in_progress", "customerResponse": customer_reply}
    assert machine(company, request_path + "/updates", update)["disposition"] == "applied"
    assert machine(company, request_path + "/updates", update)["disposition"] == "duplicate"
    target = f"/unternehmen/{slug}/anfragen/{request_id}?ansicht=konto"
    mobile = browser.new_page(viewport={"width": 390, "height": 844}, is_mobile=True, has_touch=True, ignore_https_errors=True)
    login(mobile, os.environ["ERP_ONBOARDING_EMAIL"], target, use_ui=False)
    expect(mobile.get_by_role("heading", name=title)).to_be_visible()
    detail = mobile.request.get(portal + request_path).json()
    assert detail["state"] == "in_progress" and len(detail["photos"]) == 1
    assert anonymous.request.get(portal + request_path).status == 404
    mobile.get_by_label("Bereich des Servicevorgangs").select_option("messages")
    expect(mobile.get_by_text(customer_reply, exact=True)).to_have_count(1)
    mobile.get_by_text(customer_reply, exact=True).scroll_into_view_if_needed()
    screenshot(mobile, "customer-mobile")
    capture_matrix(mobile, output, "erp-response")

    menu.get_by_role("link", name="Portalübersicht").click()
    expect(company.get_by_text("Das Portal ist das Postfach, das ERP der Arbeitsplatz.", exact=True)).to_be_visible()
    expect(company.get_by_role("heading", name="ERP-Synchronisierung")).to_be_visible()
    expect(company.get_by_text("Letzte erfolgreiche Synchronisierung", exact=False)).to_be_visible()
    capture_matrix(company, output, "erp-company-overview")
    menu.get_by_role("link", name="Anfragen").click()
    expect(company.get_by_role("link", name=title)).to_be_visible()
    screenshot(company, "company-admin")
    capture_matrix(company, output, "erp-request-inbox")
    admin = browser.new_page(**desktop)
    login(admin, os.environ["ERP_DEMO_PLATFORM_EMAIL"], "/plattform", os.environ["ERP_DEMO_PLATFORM_TOTP"])
    admin.get_by_role("navigation", name="Arbeitsbereiche").get_by_role("link", name="ERP-Verbindungen", exact=True).click()
    registration = admin.get_by_role("region", name="ERP-Registrierung")
    registration.get_by_label("ERP-Unternehmen").select_option(os.environ["ERP_DEMO_COMPANY"])
    expect(registration.get_by_text("Registriert", exact=True)).to_be_visible()
    expect(registration.get_by_text("Letzter erfolgreicher ERP-Abgleich", exact=True)).to_be_visible()
    expect(registration.get_by_text("Noch keiner", exact=True)).to_have_count(0)
    expect(registration.get_by_role("button", name="Registrierungscode erstellen")).to_be_visible()
    expect(registration.get_by_role("button", name="Installation widerrufen")).to_be_visible()
    expect(registration.get_by_role("link", name="Muster Service · ERP-Demo")).to_be_visible()
    screenshot(admin, "platform-admin")
    browser.close()

print("ERP demo passed on desktop and mobile with a submitted photo, an acknowledged ERP delivery and one customer-visible reply.")
