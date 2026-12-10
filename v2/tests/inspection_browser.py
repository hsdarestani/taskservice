"""Exercise real inspection UI against the disposable test tenant only."""
import os
import hashlib
import hmac
import json
import re
import time
from base64 import b64decode
import subprocess
from uuid import uuid4
from datetime import datetime, timedelta
from zoneinfo import ZoneInfo
from pathlib import Path
from urllib.parse import parse_qs, urlencode, urlsplit
from playwright.sync_api import expect, sync_playwright
from contrast_checks import assert_contrast

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert origin.startswith("https://127.0.0.1:")
history_request_id = os.environ["TASKSERVICE_BROWSER_REQUEST"]
reinspection_id = os.environ["TASKSERVICE_BROWSER_REINSPECTION_REQUEST"]
password = os.environ["TASKSERVICE_BROWSER_PASSWORD"]
company_path = "/unternehmen/lab/betrieb"
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)

with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"),
        args=["--no-sandbox", "--ignore-certificate-errors"])

    def sign_in(subject, width, path, workforce=True):
        context = browser.new_context(viewport={"width": width, "height": 900}, ignore_https_errors=True,
            locale="de-DE", timezone_id="Europe/Berlin")
        page = context.new_page()
        query = {"returnTo": path}
        if workforce:
            query["mode"] = "workforce"
        page.goto(f"{origin}/anmelden?{urlencode(query)}", wait_until="domcontentloaded")
        if not workforce:
            page.get_by_role("combobox", name="Sprache").select_option("en")
            expect(page.get_by_text("Keep track of appointments, messages and request progress.")).to_be_visible()
            page.get_by_role("combobox", name="Language").select_option("de")
        page.get_by_label("E-Mail-Adresse").fill(f"inspection-{subject}@taskservice-demo.invalid")
        page.get_by_label("Passwort", exact=True).fill(password)
        if subject == "platform":
            secret = bytes.fromhex(os.environ["TASKSERVICE_BROWSER_PLATFORM_TOTP"])
            step = int(time.time()) // 30
            digest = hmac.new(secret, step.to_bytes(8, "big"), hashlib.sha1).digest()
            offset = digest[-1] & 15
            code = (int.from_bytes(digest[offset:offset+4], "big") & 0x7fffffff) % 1_000_000
            page.get_by_label("Code aus der Authenticator-App (falls eingerichtet)").fill(f"{code:06d}")
        page.get_by_role("button", name="Anmelden", exact=True).click()
        page.wait_for_url(origin + path)
        session = page.request.get(origin + "/api/v1/session" + ("?session=workforce" if workforce else "")).json()
        assert session["signedIn"] and session["native"] and session["demo"] and not session["mailEnabled"]
        expected_cookie = "__Host-taskservice-workforce" if workforce else "__Host-taskservice"
        assert any(c["name"] == expected_cookie and c["httpOnly"] and c["secure"] for c in context.cookies())
        return context, page

    def review_portal(page, portal, english_heading):
        appearance = page.locator(".theme-control select")
        expect(appearance).to_have_value("system")
        page.emulate_media(color_scheme="dark", reduced_motion="reduce")
        expect(page.locator("html")).to_have_attribute("data-theme", "dark")
        appearance.select_option("light")
        expect(page.locator("html")).to_have_attribute("data-theme", "light")
        appearance.select_option("dark")
        expect(page.locator("html")).to_have_attribute("data-theme", "dark")
        page.get_by_role("combobox", name="Sprache").select_option("en")
        expect(page.get_by_role("heading", name=english_heading, exact=True)).to_be_visible()
        skip = page.get_by_role("link", name="Skip to content")
        skip.focus()
        skip.press("Enter")
        expect(page.get_by_role("main")).to_be_focused()
        for width in (360, 390, 768, 1024, 1440, 1920):
            page.set_viewport_size({"width": width, "height": 900})
            page.evaluate("window.scrollTo(0, 0)")
            assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), (portal, width)
            nav = page.get_by_role("navigation", name="Demo · Choose a workspace", exact=True)
            links = nav.locator(".demo-workspaces-content")
            switcher = nav.get_by_role("button", name="Demo · Choose a workspace", exact=True)
            if width <= 900:
                expect(links).to_be_hidden()
                switcher.focus()
                switcher.press("Enter")
                expect(switcher).to_have_attribute("aria-expanded", "true")
                expect(links).to_be_visible()
                first_link = links.get_by_role("link").first
                switcher.press("Tab")
                expect(first_link).to_be_focused()
                first_link.press("Escape")
                expect(switcher).to_be_focused()
                expect(links).to_be_hidden()
            else:
                expect(switcher).to_be_hidden()
                expect(links).to_be_visible()
            if portal != "customer":
                assert page.get_by_role("button", name="Sign out", exact=True).evaluate(
                    "el => el.getBoundingClientRect().right <= innerWidth"), (portal, width)
            else:
                expect(page.locator(".request-card > .badge").first).to_have_css("white-space", "nowrap")
            page.screenshot(path=output / f"unified-{portal}-{width}.png")
            page.get_by_role("combobox", name="Language").select_option("de")
            appearance.select_option("light")
            expect(page.locator("html")).to_have_attribute("data-theme", "light")
            assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), (portal, width, "de-light")
            page.screenshot(path=output / f"unified-light-{portal}-{width}.png")
            page.get_by_role("combobox", name="Sprache").select_option("en")
            appearance.select_option("dark")
        page.get_by_role("combobox", name="Language").select_option("de")
        appearance.select_option("system")
        page.emulate_media(color_scheme="light", reduced_motion="no-preference")

    def request_action(page, action, button="Änderung speichern"):
        page.get_by_role("combobox", name="Aktion").select_option(action)
        with page.expect_response(lambda response: response.url.endswith("/commands") and
                response.request.method == "POST") as command:
            page.get_by_role("button", name=button).click()
        assert command.value.ok, (action, command.value.status, command.value.text())

    def open_as(subject, portal, mobile=False):
        context, page = sign_in(subject, 390 if mobile else 1440, f"/unternehmen/lab/{portal}/anfragen/{request_id}")
        if mobile:
            page.get_by_role("combobox", name="Bereich des Servicevorgangs").select_option("inspection")
        else:
            page.get_by_role("tab", name="Elektroprüfung", exact=True).click()
        panel = page.locator(".inspection-panel")
        expect(panel.get_by_role("heading", name="Elektroprüfung")).to_be_visible()
        return context, page, panel

    def publish_current(filename, reason):
        preview = pub.get_by_role("link", name="Kundenfassung zur Prüfung herunterladen").first
        path = urlsplit(preview.get_attribute("href")).path
        with publish_page.expect_download() as download:
            preview.click()
        destination = output / filename
        download.value.save_as(destination)
        digest = hashlib.sha256(destination.read_bytes()).hexdigest()
        expect(pub.get_by_text("SHA-256: " + digest, exact=True)).to_be_visible()
        pub.get_by_label("Begründung der Veröffentlichung / des Widerrufs").fill(reason)
        pub.get_by_label("Ich habe die aktuelle Kundenfassung geprüft und bestätige die Weitergabe an das zugeordnete Kundenkonto.").check()
        publish_page.once("dialog", lambda dialog: dialog.accept())
        pub.get_by_role("button", name="Kundenfassung veröffentlichen").click()
        expect(pub.get_by_text(f"Veröffentlichte Kundenfassung · Dokumentversion {path.split('/')[-2]}", exact=True)).to_be_visible()
        return path, destination

    def extract_and_render(file):
        extracted = subprocess.check_output(["pdftotext", "-layout", str(file), "-"], text=True)
        pages = [page for page in extracted.split("\f") if page.strip()]
        assert len(pages) >= 2, file.name
        for number, content in enumerate(pages, start=1):
            assert f"Seite {number} von {len(pages)}" in content, (file.name, number)
        subprocess.run(["pdftoppm", "-scale-to", "1200", "-png", str(file), str(file.with_suffix(""))], check=True)
        return extracted

    def inspection_command(page, revision, body):
        state = page.request.get(origin + "/api/v1/session?session=workforce").json()
        response = page.request.post(origin + f"/api/v1/tenants/lab/requests/{reinspection_id}/inspection/commands",
            data=body, headers={"Origin": origin, "X-CSRF-Token": state["csrfToken"], "X-TaskService-Session": "workforce",
                "Idempotency-Key": str(uuid4()), "If-Match": f'"r{revision}"'})
        assert response.ok, (body["action"], response.status)

    today = datetime.now(ZoneInfo("Europe/Berlin")).date()
    platform, platform_page = sign_in("platform", 1440, "/plattform")
    review_portal(platform_page, "platform", "Platform overview")
    platform_page.get_by_role("link", name="Unternehmen", exact=True).click()
    platform_page.set_viewport_size({"width": 390, "height": 900})
    creation = platform_page.locator(".platform-create")
    creation.locator("summary").click()
    creation.get_by_label(re.compile("Portaladresse")).fill("onboarding-lab")
    creation.get_by_label("Unternehmensname").fill("Elektrodienst Onboarding")
    creation.get_by_label("Markenfarbe").fill("#0b645e")
    preview = creation.get_by_role("region", name="Vorschau des Kundenportals")
    expect(preview.get_by_text("Elektrodienst Onboarding", exact=True)).to_be_visible()
    expect(preview.get_by_text("/unternehmen/onboarding-lab", exact=True)).to_be_visible()
    assert platform_page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    creation.screenshot(path=output / "branded-company-onboarding-390.png")
    with platform_page.expect_response(lambda response: response.url.endswith("/platform/companies") and
            response.request.method == "POST") as created:
        creation.get_by_role("button", name="Unternehmen anlegen", exact=True).click()
    assert created.value.status == 201, created.value.text()
    new_record = platform_page.locator(".platform-detail-content")
    expect(new_record.get_by_role("heading", name="Erste Administration einladen")).to_be_visible()
    settings = platform_page.get_by_role("navigation", name="Unternehmenseinstellungen")
    settings.get_by_role("link", name="Übersicht", exact=True).click()
    expect(new_record.get_by_role("link", name="Kundenportal ansehen")).to_have_attribute("href", "/unternehmen/onboarding-lab")
    platform_page.get_by_role("link", name="Alle Unternehmen").click()
    platform_page.set_viewport_size({"width": 1440, "height": 900})
    platform_page.get_by_role("link", name=re.compile("Werkstatt Nord")).click()
    settings.get_by_role("link", name="Unternehmensprofil", exact=True).click()
    company_record = platform_page.locator(".platform-detail-content")
    brand = "Werkstatt Nord · Synthetischer Elektroservice"
    company_record.get_by_label("Unternehmensname").fill(brand)
    company_record.get_by_label("Markenfarbe").fill("#0b645e")
    with platform_page.expect_response(lambda response: response.url.endswith("/companies/lab/commands") and
            response.request.method == "POST") as branded:
        company_record.get_by_role("button", name="Marke ändern").click()
    assert branded.value.ok, branded.value.text()
    expect(platform_page.get_by_role("heading", name=brand, exact=True)).to_be_visible()
    settings.get_by_role("link", name="Branding", exact=True).click()
    company_record.get_by_role("region", name="Firmenlogo").get_by_label("Firmenlogo", exact=True).set_input_files({
        "name": "synthetic-company.png", "mimeType": "image/png", "buffer": b64decode(
            "iVBORw0KGgoAAAANSUhEUgAAAAMAAAADCAYAAABWKLW/AAAAFUlEQVR4nGMUCZj9nwEKmBiQAAoHAEfNAgSbCjArAAAAAElFTkSuQmCC")})
    with platform_page.expect_response(lambda response: response.url.endswith("/companies/lab/logo") and
            response.request.method == "POST") as logo:
        company_record.get_by_role("button", name="Logo veröffentlichen").click()
    assert logo.value.ok, logo.value.text()
    settings.get_by_role("link", name="Erweiterte Einstellungen", exact=True).click()
    domains = company_record.get_by_role("region", name="Eigene Portal-Domains")
    domains.get_by_label("Domainname").fill("browser-ownership.example.test")
    domains.get_by_role("button", name="Domain reservieren").click()
    expect(domains.get_by_text("_taskservice-verification.browser-ownership.example.test", exact=True)).to_be_visible()
    platform_page.set_viewport_size({"width": 390, "height": 900})
    assert platform_page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    domains.screenshot(path=output / "platform-domain-claim-390.png")
    platform_page.get_by_role("combobox", name="Sprache").select_option("en")
    domains = company_record.get_by_role("region", name="Custom portal domains")
    browser_domain = domains.get_by_role("listitem").filter(has_text="browser-ownership.example.test")
    browser_domain.get_by_role("button", name="Verify DNS").click()
    expect(domains.get_by_role("alert")).to_contain_text("approved DNS resolver is currently unavailable")
    platform_page.once("dialog", lambda dialog: dialog.accept())
    browser_domain.get_by_role("button", name="Disable domain").click()
    expect(domains.get_by_text("Domain disabled. The original portal address remains available.")).to_be_visible()
    platform_page.get_by_role("combobox", name="Language").select_option("de")
    platform_page.set_viewport_size({"width": 1440, "height": 900})
    settings.get_by_role("link", name="Tarif und Funktionen", exact=True).click()
    company_record.get_by_role("searchbox", name="Funktion suchen").fill("Unternehmenschat")
    room_policy = company_record.get_by_role("combobox", name="Unternehmenschat konfigurieren")
    with platform_page.expect_response(lambda response: response.url.endswith("/companies/lab/commands") and
            response.request.method == "POST") as room_disabled:
        room_policy.select_option("disabled")
    assert room_disabled.value.ok, room_disabled.value.text()
    denied_chat, denied_page = sign_in("tech", 390, "/unternehmen/lab/technik")
    expect(denied_page.get_by_role("link", name="Chat", exact=True)).to_have_count(0)
    assert denied_page.request.get(origin + "/api/v1/tenants/lab/rooms/company",
        headers={"X-TaskService-Session": "workforce"}).status == 404
    denied_chat.close()
    with platform_page.expect_response(lambda response: response.url.endswith("/companies/lab/commands") and
            response.request.method == "POST") as room_enabled:
        room_policy.select_option("default")
    assert room_enabled.value.ok, room_enabled.value.text()
    company_record.get_by_role("searchbox", name="Funktion suchen").fill("Ausgehende Serviceereignisse")
    outbound_setting = company_record.get_by_role("combobox", name="Ausgehende Serviceereignisse konfigurieren")
    with platform_page.expect_response(lambda response: response.url.endswith("/companies/lab/commands") and
            response.request.method == "POST") as outbound_enabled:
        outbound_setting.select_option("enabled")
    assert outbound_enabled.value.ok, outbound_enabled.value.text()
    company_record.get_by_role("searchbox", name="Funktion suchen").fill("Übergabeverzeichnis")
    handover_setting = company_record.get_by_role("combobox", name="Übergabeverzeichnis konfigurieren")
    with platform_page.expect_response(lambda response: response.url.endswith("/companies/lab/commands") and
            response.request.method == "POST") as handover_enabled:
        handover_setting.select_option("enabled")
    assert handover_enabled.value.ok, handover_enabled.value.text()
    platform_page.get_by_role("link", name="Änderungsprotokoll", exact=True).click()
    logo_audit = platform_page.get_by_role("listitem").filter(has=platform_page.get_by_text("lab", exact=True))
    expect(logo_audit.get_by_text("Firmenlogo veröffentlicht", exact=True).first).to_be_visible()
    platform.close()

    cust, cp = sign_in("customer", 390, "/unternehmen/lab", workforce=False)
    expect(cp.get_by_role("banner").get_by_role("img", name=brand, exact=True)).to_have_js_property("naturalWidth", 3)
    assert cp.evaluate("document.documentElement.style.getPropertyValue('--tenant-accent')") == "#0b645e"
    intake = cp.get_by_role("button", name="Elektroprüfung", exact=True)
    intake.focus()
    intake.press("Enter")
    wizard = cp.get_by_role("dialog")
    expect(wizard.get_by_role("heading", name="Was muss erledigt werden?")).to_be_focused()
    subject = "Elektroprüfung · synthetischer Portalablauf"
    wizard.get_by_label("Titel deiner Anfrage").fill(subject)
    wizard.get_by_role("button", name="Weiter").click()
    wizard.get_by_label("Dein Anliegen").fill("Synthetische Prüfung für den vollständigen Portalablauf.")
    wizard.get_by_role("button", name="Weiter").click()
    wizard.get_by_label("Vor- und Nachname").fill("Synthetischer Kunde")
    wizard.get_by_label("Telefonnummer").fill("+49 123456789")
    wizard.get_by_role("checkbox").check()
    with cp.expect_response(lambda response: response.url.endswith("/tenants/lab/requests") and
            response.request.method == "POST") as submitted:
        wizard.get_by_role("button", name="Anfrage absenden").click()
    assert submitted.value.status == 201, submitted.value.text()
    request_id = submitted.value.json()["id"]
    wizard.get_by_role("link", name="Zu meinem Konto").click()
    review_portal(cp, "customer", "My requests")
    expect(cp.get_by_role("link", name=subject, exact=False)).to_be_visible()
    cp.set_viewport_size({"width": 390, "height": 900})
    export_panel = cp.locator("section").filter(has=cp.get_by_role("heading", name="Deine Anfragedaten"))
    export_link = export_panel.get_by_role("link", name="Anfragedaten herunterladen")
    expect(export_link).to_be_visible()
    assert cp.evaluate("document.documentElement.scrollWidth <= innerWidth")
    export_panel.screenshot(path=output / "customer-request-export-390.png")
    with cp.expect_download() as downloaded:
        export_link.click()
    assert downloaded.value.suggested_filename == "taskservice-lab-requests.json"
    copied = json.loads(downloaded.value.path().read_text())
    assert copied["tenant"] == "lab" and any(row["id"] == request_id for row in copied["requests"])
    cp.get_by_role("link", name=subject, exact=False).click()
    cp.get_by_text("Kontaktdaten korrigieren", exact=True).click()
    correction = cp.locator(".request-contact-editor")
    correction.get_by_label("Telefonnummer").fill("+49 123456701")
    correction.evaluate("el => el.scrollIntoView({block: 'center'})")
    correction.screenshot(path=output / "customer-contact-correction-390.png")
    with cp.expect_response(lambda response: response.url.endswith("/contact-correction") and
            response.request.method == "POST") as amended:
        correction.get_by_role("button", name="Kontaktdaten speichern").click()
    assert amended.value.ok, amended.value.text()
    expect(cp.get_by_role("status").filter(has_text="Kontaktdaten gespeichert.")).to_be_visible()
    expect(cp.get_by_role("link", name="+49 123456701", exact=True)).to_be_visible()
    privacy = cp.get_by_role("region", name="Datenschutzanliegen")
    privacy.get_by_label("Anliegen auswählen").select_option("erasure")
    privacy.get_by_role("button", name="Anliegen einreichen").click()
    expect(privacy.get_by_role("status").filter(has_text="Anliegen eingereicht.")).to_be_visible()
    expect(privacy.get_by_text("Eingegangen", exact=True)).to_be_visible()
    privacy.screenshot(path=output / "customer-privacy-case-390.png")
    cp.goto(origin + "/unternehmen/lab/konto")

    register, rp = sign_in("admin", 1440, company_path)
    review_portal(rp, "company", "Service overview")
    rp.get_by_role("link", name="Integrationen", exact=True).click()
    mappings = rp.get_by_role("region", name="Externe Vorgangszuordnungen")
    expect(mappings.get_by_text("Keine Integrationsverbindung für dieses Unternehmen konfiguriert.")).to_be_visible()
    expect(mappings.get_by_role("button", name="Zuordnung speichern")).to_have_count(0)
    outbound = rp.get_by_role("region", name="Ausgehende Serviceereignisse")
    expect(outbound.get_by_text("Externe Webhook-Zustellung ist in dieser Umgebung gesperrt.")).to_be_visible()
    expect(outbound.get_by_text("Noch keine Zustellung", exact=True)).to_be_visible()
    rp.set_viewport_size({"width": 390, "height": 900})
    assert rp.evaluate("document.documentElement.scrollWidth <= innerWidth")
    mappings.screenshot(path=output / "company-mappings-held-390.png")
    failed_webhook = outbound.get_by_role("region", name="Fehlgeschlagene Webhook-Zustellungen")
    expect(failed_webhook.get_by_role("button", name="Als bearbeitet markieren")).to_be_visible()
    expect(failed_webhook.get_by_role("button", name="Erneut versuchen")).to_have_count(0)
    outbound.screenshot(path=output / "company-outbound-status-390.png")
    rp.once("dialog", lambda dialog: dialog.accept())
    failed_webhook.get_by_role("button", name="Als bearbeitet markieren").click()
    expect(failed_webhook.get_by_role("status").filter(has_text="Zustellfehler als bearbeitet markiert.")).to_be_visible()
    expect(failed_webhook.get_by_text("Keine offenen Zustellfehler.")).to_be_visible()
    rp.set_viewport_size({"width": 1440, "height": 900})
    rp.get_by_role("link", name="Team und Rechte", exact=True).click()
    with rp.expect_download() as downloaded:
        rp.get_by_role("link", name="Übergabeverzeichnis herunterladen", exact=True).click()
    assert downloaded.value.suggested_filename == "taskservice-lab-handover-inventory.json"
    inventory = json.loads(downloaded.value.path().read_text())
    assert inventory["company"]["slug"] == "lab" and any(record["id"] == request_id for record in inventory["requests"])
    failures = rp.get_by_role("region", name="Fehlgeschlagene E-Mail-Zustellungen")
    expect(failures.get_by_text("Die manuelle E-Mail-Zustellung ist in dieser Umgebung gesperrt.")).to_be_visible()
    expect(failures.get_by_role("button", name="Erneut versuchen")).to_have_count(0)
    rp.set_viewport_size({"width": 390, "height": 900})
    assert rp.evaluate("document.documentElement.scrollWidth <= innerWidth")
    failures.screenshot(path=output / "company-mail-recovery-390.png")
    rp.once("dialog", lambda dialog: dialog.accept())
    failures.get_by_role("button", name="Als bearbeitet markieren").click()
    expect(failures.get_by_text("Zustellfehler als bearbeitet markiert.")).to_be_visible()
    expect(failures.get_by_text("Keine offenen Zustellfehler.")).to_be_visible()
    privacy_queue = rp.get_by_role("region", name="Datenschutzanliegen")
    privacy_queue.get_by_role("button", name="Bearbeitung beginnen").click()
    privacy_queue.get_by_role("button", name="Bestätigen").click()
    expect(privacy_queue.get_by_text("Löschung · In Bearbeitung", exact=True)).to_be_visible()
    privacy_queue.get_by_role("button", name="Zurückstellen").click()
    privacy_queue.get_by_label("Interne Entscheidungsreferenz (keine personenbezogenen Daten)").fill("QA-REVIEW-HOLD")
    privacy_queue.get_by_role("button", name="Bestätigen").click()
    expect(privacy_queue.get_by_text("Löschung · Zurückgestellt", exact=True)).to_be_visible()
    expect(privacy_queue.get_by_role("button", name="Abschließen")).to_have_count(0)
    privacy_queue.screenshot(path=output / "company-privacy-hold-390.png")
    rp.set_viewport_size({"width": 1440, "height": 900})
    rp.get_by_role("link", name="Unternehmenschat", exact=True).click()
    company_chat = rp.locator("#conversations")
    company_chat.get_by_role("textbox").fill("Synthetische Einsatzbesprechung im Unternehmen")
    company_chat.get_by_role("button", name="Nachricht senden", exact=True).click()
    expect(company_chat.get_by_text("Synthetische Einsatzbesprechung im Unternehmen", exact=True)).to_be_visible()
    rp.get_by_role("link", name="Übersicht", exact=True).click()
    queue = rp.get_by_role("combobox", name="Vorgangsliste")
    expect(queue).to_be_visible()
    with rp.expect_response(lambda response: "queue=dispatch" in response.url) as dispatch_list:
        queue.select_option("dispatch")
    assert dispatch_list.value.ok
    assert all(row["state"] in ("triage", "assigned") for row in dispatch_list.value.json()["items"])
    rp.goto(origin + company_path + "#register", wait_until="domcontentloaded")
    records = rp.locator(".asset-register")
    for label in ("Inspection browser customer", "Inspection browser building", "Inspection browser asset"):
        records.get_by_role("button", name="Anlegen", exact=True).click()
        records.get_by_label("Bezeichnung").fill(label)
        records.get_by_label("Referenz / Kennzeichen").fill("BROWSER-015")
        records.get_by_label("Beschreibung").fill("Synthetic browser register")
        records.get_by_role("button", name="Speichern", exact=True).click()
        expect(records.get_by_role("heading", name=label, exact=True)).to_be_visible()
    expect(records.get_by_role("img", name="QR-Code zum geschützten Anlagenpass")).to_be_visible()
    asset_id = parse_qs(urlsplit(rp.url).query)["register"][0]
    rp.goto(origin + company_path + "#qualifications", wait_until="domcontentloaded")
    qualifications = rp.locator(".qualification-register")
    expect(qualifications.get_by_role("heading", name="Qualifikationen und Prüfberechtigungen")).to_be_visible()
    rp.get_by_role("combobox", name="Sprache").select_option("en")
    for person, permission in (("tech", "Document inspection"), ("reviewer", "Approve inspection documentation")):
        name = f"inspection-{person}"
        qualifications.get_by_label("Search employees").fill(name)
        member = qualifications.locator(".instrument-row").filter(has=rp.get_by_text(name, exact=True))
        member.get_by_role("button", name="Edit qualification").click()
        form = qualifications.locator("form")
        form.get_by_label("Qualification title").fill("Synthetic inspection qualification")
        form.get_by_label("Evidence / reference").fill("QUAL-BROWSER-018")
        form.get_by_label("Valid from").fill(str(today - timedelta(days=5)))
        form.get_by_label("Valid until").fill(str(today + timedelta(days=30)))
        form.get_by_label("Periodic inspection", exact=True).check()
        form.get_by_label("Inspection after repair", exact=True).check()
        form.get_by_label(permission, exact=True).check()
        form.get_by_role("button", name="Save", exact=True).click()
        expect(member.get_by_text("QUAL-BROWSER-018", exact=False)).to_be_visible()
        member.get_by_role("button", name="Qualification history").click()
        expect(qualifications.get_by_role("heading", name=f"Qualification history · {name}")).to_be_visible()
    rp.get_by_role("combobox", name="Language").select_option("de")
    rp.goto(origin + "/unternehmen/lab/betrieb#instruments", wait_until="domcontentloaded")
    area = rp.locator(".instrument-register")
    expect(area.get_by_role("heading", name="Messgeräte und Kalibrierung")).to_be_visible()
    rp.get_by_role("combobox", name="Sprache").select_option("en")
    area.get_by_role("button", name="Register instrument").click()
    area.get_by_label("Test instrument", exact=True).fill("Browser QA meter")
    area.get_by_label("Serial number", exact=True).fill("QA-BROWSER-017")
    area.get_by_label("Calibration evidence / reference").fill("CAL-BROWSER-017")
    area.get_by_label("Calibrated on").fill(str(today - timedelta(days=5)))
    area.get_by_label("Valid until").fill(str(today + timedelta(days=30)))
    area.get_by_role("button", name="Save", exact=True).click()
    expect(area.get_by_text("Browser QA meter", exact=True)).to_be_visible()
    area.locator(".instrument-row").filter(has_text="Browser QA meter").get_by_role("button", name="Calibration history").click()
    expect(area.get_by_role("heading", name="Calibration history · QA-BROWSER-017")).to_be_visible()
    register.close()

    admin, page = sign_in("admin", 1440, f"{company_path}/anfragen/{request_id}")
    page.get_by_role("tab", name="Bearbeiten", exact=True).click()
    request_action(page, "triage")
    page.get_by_role("combobox", name="Aktion").select_option("assign")
    assignment = page.get_by_role("combobox", name="Fachkraft", exact=True)
    assignment.fill("inspection-tech")
    expect(page.get_by_role("option", name="inspection-tech", exact=True)).to_be_visible()
    assignment.press("Enter")
    with page.expect_response(lambda response: response.url.endswith("/commands") and
            response.request.method == "POST") as assigned:
        page.get_by_role("button", name="Änderung speichern").click()
    assert assigned.value.ok, assigned.value.text()
    panel = page.locator(".inspection-panel")
    tomorrow = (datetime.now(ZoneInfo("Europe/Berlin")) + timedelta(days=1)).date()
    calendar = admin.new_page()
    calendar.goto(origin + company_path + "#dispatch")
    availability = calendar.locator(".working-availability")
    availability.get_by_text("Arbeitszeiten und Abwesenheiten", exact=True).click()
    member_picker = availability.get_by_role("combobox", name="Fachkraft für Verfügbarkeit")
    member_picker.fill("inspection-tech")
    member_picker.press("Enter")
    availability.get_by_role("checkbox", name="Termine auf Arbeitszeiten begrenzen").check()
    availability.get_by_role("button", name="Arbeitszeitfenster hinzufügen").click()
    hours = availability.get_by_role("group", name="Arbeitszeitfenster 1")
    hours.get_by_label("Wochentag").select_option(str(tomorrow.isoweekday()))
    hours.get_by_label("Beginn", exact=True).fill("08:00")
    hours.get_by_label("Ende", exact=True).fill("17:00")
    availability.get_by_role("button", name="Abwesenheit hinzufügen").click()
    absence = availability.get_by_role("group", name="Abwesenheit 1")
    absence.get_by_label("Beginn", exact=True).fill(f"{tomorrow}T08:30")
    absence.get_by_label("Ende", exact=True).fill(f"{tomorrow}T09:00")
    availability.get_by_role("button", name="Einsatzverfügbarkeit speichern").click()
    expect(availability.get_by_text("Einsatzverfügbarkeit gespeichert.")).to_be_visible()
    for width in (390, 768, 1024, 1440):
        calendar.set_viewport_size({"width": width, "height": 900})
        assert calendar.evaluate("document.documentElement.scrollWidth <= innerWidth")
        availability.screenshot(path=output / f"working-availability-{width}.png")
    calendar.close()
    page.get_by_role("tab", name="Überblick", exact=True).click()
    page.get_by_label("Priorität", exact=True).select_option("urgent")
    page.get_by_role("button", name="Priorität speichern", exact=True).click()
    expect(page.get_by_text("Priorität gespeichert.", exact=True)).to_be_visible()
    page.goto(origin + "/unternehmen/lab/betrieb?queue=priority#overview")
    expect(page.get_by_role("combobox", name="Vorgangsliste")).to_have_value("priority")
    expect(page.get_by_role("button", name="Priorisierte offene Vorgänge", exact=True)).to_have_attribute("aria-pressed", "true")
    page.get_by_role("combobox", name="Priorität", exact=True).select_option("urgent")
    row = page.locator("tr").filter(has=page.locator(f'a[href$="{request_id}?queue=priority"]'))
    expect(row.get_by_text("Priorität · Dringend")).to_be_visible()
    for width in (390, 768, 1024, 1440):
        page.set_viewport_size({"width": width, "height": 900})
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
        page.screenshot(path=output / f"company-dispatch-priority-{width}.png")
    filters = page.locator(".workspace-filters")
    assert filters.get_by_role("combobox", name="Priorität").bounding_box()["y"] == filters.get_by_role(
        "combobox", name="Sortierung").bounding_box()["y"]
    row.get_by_role("link").click()
    expect(page.get_by_role("link", name="Zurück zu den Vorgängen")).to_have_attribute("href", re.compile(r"queue=priority"))
    page.get_by_role("tab", name="Bearbeiten", exact=True).click()
    page.get_by_role("combobox", name="Aktion").select_option("schedule")
    page.locator('input[name="startsAt"]').fill(f"{tomorrow}T08:40")
    page.locator('input[name="endsAt"]').fill(f"{tomorrow}T08:50")
    page.get_by_role("button", name="Belegung der zugewiesenen Fachkraft prüfen").click()
    expect(page.get_by_text("inspection-tech · Abwesend", exact=True)).to_be_visible()
    with page.expect_response(lambda response: response.url.endswith("/commands") and response.request.method == "POST") as blocked:
        page.get_by_role("button", name="Änderung speichern").click()
    assert blocked.value.status == 409 and blocked.value.json()["code"] == "technician_absent"
    page.locator('input[name="startsAt"]').fill(f"{tomorrow}T10:00")
    page.locator('input[name="endsAt"]').fill(f"{tomorrow}T10:30")
    page.get_by_role("button", name="Belegung der zugewiesenen Fachkraft prüfen").click()
    expect(page.get_by_text("inspection-tech · Kalender frei", exact=True)).to_be_visible()
    page.screenshot(path=output / "company-assigned-slot-check.png")
    page.locator('input[name="endsAt"]').fill(f"{tomorrow}T11:00")
    expect(page.get_by_text("inspection-tech · Kalender frei", exact=True)).to_have_count(0)
    with page.expect_response(lambda response: response.url.endswith("/commands") and response.request.method == "POST") as scheduled:
        page.get_by_role("button", name="Änderung speichern").click()
    assert scheduled.value.status == 200
    cp.get_by_role("link", name=subject, exact=False).click()
    cp.set_viewport_size({"width": 768, "height": 900})
    expect(cp.get_by_role("heading", name=subject, exact=True)).to_be_visible()
    cp.get_by_role("combobox", name="Bereich des Servicevorgangs").select_option("actions")
    request_action(cp, "confirm_appointment", "Termin bestätigen")
    page.get_by_role("tab", name="Elektroprüfung", exact=True).click()
    panel.get_by_label("Anlage suchen").fill("Inspection browser asset")
    panel.get_by_label("Anlage", exact=True).select_option(label="Inspection browser asset · BROWSER-015")
    panel.get_by_label("Prüfart").select_option("periodic")
    panel.get_by_role("button", name="Prüfung anlegen").click()
    expect(panel.get_by_label("Messgerät", exact=True)).to_be_visible()
    admin.close()

    tech, dashboard = sign_in("tech", 390, "/unternehmen/lab/technik")
    review_portal(dashboard, "technician", "My jobs")
    dashboard.get_by_role("link", name="Chat", exact=True).click()
    expect(dashboard.get_by_text("Synthetische Einsatzbesprechung im Unternehmen", exact=True)).to_be_visible()
    dashboard.close()
    page = tech.new_page()
    page.set_viewport_size({"width": 390, "height": 900})
    page.goto(origin + f"/unternehmen/lab/technik/anfragen/{request_id}")
    technician_sections = page.get_by_role("combobox", name="Bereich des Servicevorgangs")
    technician_sections.select_option("actions")
    page.get_by_role("combobox", name="Aktion").select_option("arrival")
    page.get_by_label("Anfahrt", exact=True).select_option("arrived")
    request_action(page, "arrival")
    request_action(page, "start")
    technician_sections.select_option("report")
    work_report = page.locator("section").filter(has=page.get_by_role("heading", name="Arbeitsbericht", exact=True))
    work_report.get_by_label("Tätigkeit 1").fill("Synthetische Messungen durchgeführt")
    work_report.get_by_label("Dauer in Minuten").fill("45")
    work_report.get_by_label("Ergebnis").fill("Protokoll verweist auf den festgestellten Mangel.")
    work_report.get_by_role("button", name="Bericht einreichen").click()
    expect(work_report.get_by_text("Zur Prüfung eingereicht", exact=False).first).to_be_visible()
    technician_sections.select_option("inspection")
    panel = page.locator(".inspection-panel")
    page.get_by_role("combobox", name="Darstellung").select_option("dark")
    expect(page.locator("html")).to_have_attribute("data-theme", "dark")
    page.get_by_role("combobox", name="Sprache").select_option("en")
    expect(panel.get_by_role("heading", name="Electrical inspection")).to_be_visible()
    panel.get_by_role("link", name="Open equipment passport").click()
    page.wait_for_url(origin + f"/unternehmen/lab/anlagen/{asset_id}")
    expect(page.get_by_role("heading", name="Equipment passport")).to_be_visible()
    expect(page.get_by_role("heading", name="Inspection browser asset")).to_be_visible()
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    page.go_back()
    request_sections = page.get_by_role("combobox", name="Request section")
    request_sections.select_option("overview")
    evidence = page.get_by_role("region", name="Internal work photos")
    png = b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+lpb8AAAAASUVORK5CYII=")
    evidence.get_by_label("Work photo", exact=True).set_input_files({
        "name": "synthetic-evidence.png", "mimeType": "image/png", "buffer": png,
    })
    with page.expect_response(lambda response: response.url.endswith("/work-photos") and response.request.method == "POST") as uploaded:
        evidence.get_by_role("button", name="Add work photo").click()
    assert uploaded.value.status == 201
    expect(evidence.get_by_text("Work photo uploaded for scanning.")).to_be_visible()
    photo_id = uploaded.value.json()["id"]
    for attempt in range(10):
        if evidence.get_by_role("link", name="Download work photo 1").is_visible():
            break
        evidence.get_by_role("button", name="Refresh").click()
        page.wait_for_timeout(500)
    expect(evidence.get_by_role("link", name="Download work photo 1")).to_be_visible()
    page.screenshot(path=output / "technician-work-photo-mobile.png")
    request_sections.select_option("inspection")
    panel.get_by_label("Inspection basis / applicable requirements").fill("Synthetic browser test")
    panel.get_by_label("Search instruments").fill("QA-BROWSER-017")
    panel.get_by_label("Registered test instrument").select_option(label="Browser QA meter · QA-BROWSER-017")
    expect(panel.get_by_label("Test instrument", exact=True)).to_have_value("Browser QA meter")
    expect(panel.get_by_label("Instrument identifier / serial number")).to_have_value("QA-BROWSER-017")
    for measurement in range(1, 21):
        panel.get_by_role("button", name="Add measurement").click()
        panel.get_by_label("Quantity / measurement point").last.fill(f"Synthetic measurement {measurement:02d}")
        panel.get_by_label("Measured value").last.fill("1.25")
        panel.get_by_label("Unit", exact=True).last.fill("V")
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
    page.goto(origin + "/unternehmen/lab/technik", wait_until="domcontentloaded")
    expect(page.get_by_role("heading", name="Today’s assignments")).to_be_visible()
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    tech.close()

    reviewer, page = sign_in("reviewer", 1440, company_path)
    review_queue = page.get_by_role("combobox", name="Vorgangsliste")
    review_queue.select_option("inspection-review")
    review_link = page.locator(f'a[href$="{request_id}?queue=inspection-review"]')
    expect(review_link).to_be_visible()
    review_link.click()
    expect(page.get_by_role("tab", name="Elektroprüfung", exact=True)).to_have_attribute("aria-selected", "true")
    panel = page.locator(".inspection-panel")
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_have_value("fail")
    expect(panel.get_by_text("CAL-BROWSER-017", exact=False).first).to_be_visible()
    panel.get_by_label("Begründung der Prüfentscheidung").fill("Synthetic independent review")
    expect(panel.get_by_role("button", name="Dokumentation freigeben")).to_be_disabled()
    panel.get_by_label("Ich bestätige die fachliche Prüfung der Dokumentation.").check()
    page.once("dialog", lambda dialog: dialog.accept())
    panel.get_by_role("button", name="Dokumentation freigeben").click()
    expect(panel.get_by_text("Dokumentation geprüft", exact=False).first).to_be_visible()
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_have_value("fail")
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_be_disabled()
    assert_contrast(page, [".inspection-panel h2", ".inspection-panel h3", ".inspection-panel label"])
    archive = panel.get_by_role("link", name="Prüfprotokoll herunterladen")
    expect(archive).to_have_count(1)
    internal_path = urlsplit(archive.get_attribute("href")).path
    with page.expect_download() as download:
        archive.click()
    first_pdf = output / "inspection-original.pdf"
    download.value.save_as(first_pdf)
    original_hash = hashlib.sha256(first_pdf.read_bytes()).hexdigest()
    expect(panel.get_by_text("SHA-256: " + original_hash, exact=True)).to_be_visible()
    page.screenshot(path=output / "inspection-reviewed-desktop.png")
    page.get_by_role("tab", name="Arbeitsbericht", exact=True).click()
    work_report = page.locator("section").filter(has=page.get_by_role("heading", name="Arbeitsbericht", exact=True))
    work_report.get_by_role("button", name="Bericht genehmigen").click()
    expect(work_report.get_by_text("Version 1 · Geprüft", exact=True).first).to_be_visible()
    page.get_by_role("link", name="Zurück zu den Vorgängen").click()
    expect(review_queue).to_have_value("inspection-review")
    expect(page.get_by_text("Hier gibt es noch keine Vorgänge.")).to_be_visible()
    expect(review_link).to_have_count(0)
    reviewer.close()

    publisher, publish_page = sign_in("publisher", 1024, company_path)
    publish_page.get_by_role("combobox", name="Vorgangsliste").select_option("inspection-publication")
    publish_page.locator(f'a[href$="{request_id}?queue=inspection-publication"]').click()
    expect(publish_page.get_by_role("tab", name="Kundenprotokoll", exact=True)).to_have_attribute("aria-selected", "true")
    pub = publish_page.locator(".inspection-publication")
    expect(pub.get_by_role("heading", name="Prüfprotokolle für Kunden")).to_be_visible()
    initial_path, initial_preview = publish_current("inspection-customer-initial.pdf", "Synthetic initial publication")
    initial_text = extract_and_render(initial_preview)
    assert "Synthetic measurement 20" in initial_text
    assert "inspection-reviewer" not in initial_text

    customer_path = f"/unternehmen/lab/anfragen/{request_id}"
    cp.goto(origin + customer_path)
    preferences = cust.new_page()
    preferences.goto(origin + "/unternehmen/lab/konto", wait_until="domcontentloaded")
    email_setting = preferences.get_by_role("checkbox", name="E-Mail für neue Dokumente")
    expect(email_setting).to_be_checked()
    email_setting.click()
    expect(preferences.get_by_text("Benachrichtigungseinstellung gespeichert.")).to_be_visible()
    expect(email_setting).not_to_be_checked()
    preferences.reload(wait_until="domcontentloaded")
    expect(email_setting).not_to_be_checked()
    email_setting.click()
    expect(preferences.get_by_text("Benachrichtigungseinstellung gespeichert.")).to_be_visible()
    expect(email_setting).to_be_checked()
    assert email_setting.evaluate("""el => {
        const bounds = el.getBoundingClientRect();
        return bounds.width === 18 && bounds.height === 18 && getComputedStyle(el.parentElement).display === 'flex';
    }""")
    preferences.get_by_role("button", name="Demo · Arbeitsbereich wählen", exact=True).click()
    assert preferences.locator(".demo-workspaces-links").evaluate(
        "el => getComputedStyle(el).gridTemplateColumns.split(' ').length") == 2
    assert preferences.evaluate("document.documentElement.scrollWidth <= innerWidth")
    preferences.screenshot(path=output / "notification-preferences-customer-768.png")
    preferences.close()
    assert cp.request.get(origin + internal_path).status == 404
    assert cp.request.get(origin + "/api/v1/tenants/lab/register?parent=" + asset_id).status == 403
    response = cp.request.get(origin + initial_path)
    assert response.ok and response.body() == initial_preview.read_bytes()
    assert "no-store" in response.headers["cache-control"]
    stranger, sp = sign_in("stranger", 768, "/unternehmen/lab/konto", workforce=False)
    assert sp.request.get(origin + initial_path).status == 404
    stranger.close()
    foreign, fp = sign_in("foreign", 1024, "/unternehmen/other/betrieb")
    assert fp.request.get(origin + initial_path + "?session=workforce").status == 404
    assert fp.request.get(origin + initial_path.replace("/tenants/lab/", "/tenants/other/") + "?session=workforce").status == 404
    foreign.close()

    tech, page, panel = open_as("tech", "technik", mobile=True)
    panel.get_by_label("Durchgeführte Maßnahmen und Nachweise").fill("Synthetic correction evidence")
    panel.get_by_role("button", name="Maßnahmen dokumentieren").click()
    expect(panel.get_by_role("heading", name="Mängelbeseitigung · Maßnahmen dokumentiert")).to_be_visible()
    tech.close()

    reviewer, page, panel = open_as("reviewer", "betrieb")
    panel.get_by_label("Begründung der Prüfentscheidung").fill("Synthetic review of corrective documentation")
    panel.get_by_label("Ich bestätige die fachliche Prüfung der Dokumentation.").check()
    page.once("dialog", lambda dialog: dialog.accept())
    panel.get_by_role("button", name="Maßnahmen geprüft", exact=True).click()
    expect(panel.get_by_role("heading", name="Mängelbeseitigung · Maßnahmen geprüft")).to_be_visible()
    archive = panel.get_by_role("link", name="Prüfprotokoll herunterladen")
    expect(archive).to_have_count(2)
    with page.expect_download() as download:
        archive.first.click()
    corrected_pdf = output / "inspection-corrective-actions.pdf"
    download.value.save_as(corrected_pdf)
    with page.expect_download() as download:
        archive.last.click()
    unchanged = output / "inspection-original-retrieved.pdf"
    download.value.save_as(unchanged)
    assert hashlib.sha256(unchanged.read_bytes()).hexdigest() == original_hash
    for file in (first_pdf, corrected_pdf):
        extracted = extract_and_render(file)
        for term in ("Elektroprüfprotokoll", "NICHT BESTANDEN", "QA-BROWSER-017", "QUAL-BROWSER-018", "inspection-reviewer", "Synthetic measurement 20"):
            assert term in extracted, (term, file.name)
        if file == corrected_pdf:
            assert "Synthetic correction evidence" in extracted
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_have_value("fail")
    reviewer.close()

    pub.get_by_role("button", name="Aktualisieren").click()
    expect(pub.get_by_role("link", name="Kundenfassung zur Prüfung herunterladen")).to_have_count(2)
    replacement_path, customer_pdf = publish_current("inspection-customer-preview.pdf", "Synthetic replacement publication")
    extracted = extract_and_render(customer_pdf)
    for term in ("Kundenfassung", "NICHT BESTANDEN", "QA-BROWSER-017", "Synthetic correction evidence", "Synthetic measurement 20"):
        assert term in extracted, term
    for private in ("QUAL-BROWSER-018", "CAL-BROWSER-017", "inspection-reviewer", "Synthetic independent review", "Synthetic review of corrective documentation"):
        assert private not in extracted, private
    assert replacement_path != initial_path and cp.request.get(origin + initial_path).status == 404
    assert publish_page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    publish_page.screenshot(path=output / "inspection-publication-company-1024.png")
    customer_sections = cp.get_by_role("combobox", name="Bereich des Servicevorgangs")
    expect(cp.get_by_role("heading", name="Interne Einsatzfotos")).to_have_count(0)
    assert cp.request.get(origin + f"/api/v1/tenants/lab/requests/{request_id}/photos/{photo_id}").status == 404
    customer_sections.select_option("inspection-publication")
    customer_area = cp.locator(".inspection-publication")
    expect(customer_sections.get_by_role("option", name="Elektroprüfung", exact=True)).to_have_count(0)
    with cp.expect_download() as download:
        customer_area.get_by_role("link", name="Kundenprotokoll herunterladen").click()
    delivered = output / "inspection-customer-delivered.pdf"
    download.value.save_as(delivered)
    assert delivered.read_bytes() == customer_pdf.read_bytes()
    assert cp.evaluate("document.documentElement.scrollWidth <= innerWidth")
    cp.screenshot(path=output / "inspection-publication-customer-768.png")
    pub.get_by_label("Begründung der Veröffentlichung / des Widerrufs").fill("Synthetic revocation")
    publish_page.once("dialog", lambda dialog: dialog.accept())
    pub.get_by_role("button", name="Kundenzugriff widerrufen").click()
    expect(pub.get_by_text("Keine Kundenfassung veröffentlicht.", exact=True)).to_be_visible()
    customer_area.get_by_role("button", name="Aktualisieren").click()
    expect(customer_area.get_by_role("link", name="Kundenprotokoll herunterladen")).to_have_count(0)
    expect(customer_area.get_by_text("Hier erscheint Ihr Prüfprotokoll, sobald es veröffentlicht wurde.")).to_be_visible()
    assert cp.request.get(origin + replacement_path).status == 404

    publish_page.get_by_role("tab", name="Arbeitsbericht", exact=True).click()
    work_report = publish_page.locator("section").filter(has=publish_page.get_by_role(
        "heading", name="Arbeitsbericht", exact=True))
    work_report.get_by_role("button", name="Für den Kunden veröffentlichen").click()
    expect(work_report.get_by_text("Version 1 · Veröffentlicht", exact=True).first).to_be_visible()
    publish_page.get_by_role("tab", name="Bearbeiten", exact=True).click()
    request_action(publish_page, "complete")
    cp.reload(wait_until="domcontentloaded")
    expect(cp.get_by_role("heading", name=subject, exact=True)).to_be_visible()
    customer_sections.select_option("report")
    download = cp.get_by_role("link", name="Arbeitsbericht als PDF herunterladen")
    expect(download).to_be_visible()
    delivered_report = cp.request.get(origin + download.get_attribute("href"))
    assert delivered_report.ok and delivered_report.body().startswith(b"%PDF-")
    customer_sections.select_option("timeline")
    expect(cp.get_by_role("heading", name="Vorgangsverlauf", exact=True)).to_be_visible()
    expect(cp.locator("main").get_by_text("Erledigt", exact=True).first).to_be_visible()

    # Keep the customer account and use its seeded history fixture for pagination and reconnect.
    cp.goto(origin + f"/unternehmen/lab/anfragen/{history_request_id}")
    expect(cp.get_by_role("combobox", name="Bereich des Servicevorgangs")).to_be_visible()
    cp.evaluate("""() => {
        const RealWebSocket = window.WebSocket;
        window.acceptChatSocket = false;
        window.WebSocket = class extends RealWebSocket {
            constructor(url, protocols) {
                if (!window.acceptChatSocket) throw new Error("Synthetic WebSocket connection failure");
                super(url, protocols);
                window.chatSocket = this;
            }
        };
    }""")
    customer_sections.select_option("messages")
    messages = cp.locator(".messages")
    expect(messages.get_by_text("Synthetic chat history 105", exact=True)).to_be_visible()
    expect(messages.get_by_text("Synthetic chat history 1", exact=True)).to_have_count(0)
    expect(cp.get_by_role("status").filter(has_text="Live-Verbindung wird wiederhergestellt.")).to_be_visible()
    cp.get_by_role("button", name="Ältere Nachrichten").click()
    expect(messages.get_by_text("Synthetic chat history 1", exact=True)).to_be_visible()
    cp.evaluate("window.acceptChatSocket = true")
    reconnecting = cp.get_by_role("status").filter(has_text="Live-Verbindung wird wiederhergestellt.")
    expect(reconnecting).to_have_count(0, timeout=18000)
    assert cp.evaluate("window.chatSocket.readyState === WebSocket.OPEN")
    cp.evaluate("""() => {
        window.acceptChatSocket = false;
        window.chatSocket.close();
    }""")
    cust.set_offline(True)
    expect(reconnecting).to_be_visible()
    session = publish_page.request.get(origin + "/api/v1/session?session=workforce").json()
    headers = {"Origin": origin, "X-CSRF-Token": session["csrfToken"], "X-TaskService-Session": "workforce"}
    room = origin + f"/api/v1/tenants/lab/rooms/customer?requestId={history_request_id}"
    for body in ("Synthetic chat while offline 1", "Synthetic chat while offline 2"):
        response = publish_page.request.post(room, data={"body": body}, headers={**headers, "Idempotency-Key": str(uuid4())})
        assert response.status == 201
    cp.evaluate("window.acceptChatSocket = true")
    cust.set_offline(False)
    for body in ("Synthetic chat while offline 1", "Synthetic chat while offline 2"):
        message = messages.get_by_text(body, exact=True)
        expect(message).to_be_visible(timeout=18000)
        expect(message).to_have_count(1)
    expect(reconnecting).to_have_count(0, timeout=18000)
    assert messages.locator("li").all_text_contents()[-1].endswith("Synthetic chat while offline 2")
    cp.screenshot(path=output / "conversation-recovered-customer-768.png")

    cust.close()
    publisher.close()

    planner, plan_page = sign_in("admin", 390, company_path)
    plan_page.goto(origin + "/unternehmen/lab/betrieb#inspection-schedules", wait_until="domcontentloaded")
    planning = plan_page.locator(".inspection-schedules")
    expect(planning.get_by_role("heading", name="Prüfplanung und Fälligkeiten")).to_be_visible()
    plan_page.get_by_role("combobox", name="Darstellung").select_option("dark")
    planning.get_by_role("button", name="Prüftermin anlegen").click()
    form = planning.locator("form")
    form.get_by_label("Terminart").select_option("reinspection")
    form.get_by_label("Ausgangsprüfung").select_option(value=request_id)
    form.get_by_label("Fällig am").fill(str(today - timedelta(days=1)))
    form.get_by_label("Begründung der Terminplanung").fill("Synthetic browser deadline")
    form.get_by_role("button", name="Speichern", exact=True).click()
    expect(planning.get_by_text("Synthetic browser deadline", exact=True)).to_be_visible()
    planning.get_by_label("Fälligkeiten filtern").select_option("overdue")
    expect(planning.get_by_text("Synthetic browser deadline", exact=True)).to_be_visible()
    assert plan_page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    assert_contrast(plan_page, [".inspection-schedules h2", ".inspection-schedules label", ".inspection-schedules .badge", ".inspection-schedules .primary"])
    inspection_command(plan_page, 0, {"action": "create", "assetId": asset_id, "template": "repair"})
    tech, tech_page = sign_in("tech", 390, "/unternehmen/lab/technik")
    inspection_command(tech_page, 1, {"action": "submit", "evidence": {
        "basis": "Synthetic reinspection basis", "instrument": "Synthetic manual instrument", "instrumentId": "QA-REPAIR",
        "notes": "Synthetic reinspection evidence", "assessment": "pass", "defects": "",
        "measurements": [{"label": "Synthetic result", "value": 1.25, "unit": "V", "note": ""}]
    }})
    tech.close()
    reviewer, review_page = sign_in("reviewer", 1440, company_path)
    inspection_command(review_page, 2, {"action": "approve", "reason": "Synthetic independent reinspection review", "attested": True})
    reviewer.close()
    planning.get_by_role("button", name="Neue Prüfung zuordnen").click()
    form = planning.locator("form")
    form.get_by_label("Neue geprüfte Prüfung").select_option(value=reinspection_id)
    form.get_by_label("Begründung der Terminplanung").fill("Synthetic reinspection closed")
    plan_page.once("dialog", lambda dialog: dialog.accept())
    form.get_by_role("button", name="Speichern", exact=True).click()
    expect(planning.get_by_text("Synthetic browser deadline", exact=True)).to_have_count(0)
    planning.get_by_label("Fälligkeiten filtern").select_option("closed")
    closed = planning.locator(".instrument-row").filter(has_text="Synthetic reinspection closed")
    expect(closed.get_by_text("Abgeschlossen", exact=True)).to_be_visible()
    expect(closed.get_by_role("link", name="Letzte zugeordnete Prüfung")).to_have_attribute("href", re.compile(reinspection_id))
    plan_page.screenshot(path=output / "reinspection-closed-mobile.png")
    planner.close()
    browser.close()
print("Native-session inspection, multi-page PDF archives, customer replacement/revocation and deadline planning passed.")
