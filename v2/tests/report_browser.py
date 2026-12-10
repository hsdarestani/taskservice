"""Exercise the report workflow against a disposable V2 app served by the .NET test assembly."""
from base64 import b64decode
import os
import re
from datetime import datetime, timedelta
from zoneinfo import ZoneInfo
from time import monotonic, sleep
from pathlib import Path

from playwright.sync_api import expect, sync_playwright
from contrast_checks import assert_contrast

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
if not origin.startswith("https://127.0.0.1:"):
    raise ValueError("The report acceptance scenario must use the loopback test server.")

path = "/unternehmen/lab/anfragen/" + os.environ["TASKSERVICE_BROWSER_REQUEST"]
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)
portal_viewports = ((360, 780), (390, 844), (768, 1024), (1024, 768), (1440, 900), (1920, 1080))


def skip_to_content(page):
    location = page.url
    skip = page.get_by_role("link", name="Zum Inhalt", exact=True)
    skip.focus()
    skip.press("Enter")
    expect(page.get_by_role("main")).to_be_focused()
    assert page.url == location, "Skip link changed the current workspace section"


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(
        executable_path=os.environ.get("TASKSERVICE_CHROMIUM"),
        args=["--no-sandbox", "--ignore-certificate-errors"],
    )

    platform = browser.new_context(viewport={"width": 1440, "height": 900}, ignore_https_errors=True,
        extra_http_headers={"X-Test-Subject": "platform-admin", "X-Test-Mfa": "1"})
    platform_page = platform.new_page()
    platform_page.goto(origin + "/plattform", wait_until="domcontentloaded")
    expect(platform_page.get_by_role("heading", name="Plattformübersicht")).to_be_visible()
    operational = platform_page.get_by_role("region", name="Systemstatus")
    expect(operational.get_by_text("Bereitschaft blockiert")).to_be_visible()
    expect(operational.get_by_text("Bereitstellungskonfiguration")).to_be_visible()
    with platform_page.expect_response(lambda response: response.url.endswith("/system-status")) as readiness:
        operational.get_by_role("button", name="Status aktualisieren").click()
    assert readiness.value.status == 200 and readiness.value.json()["readiness"] == "blocked"
    appearance = platform_page.get_by_role("combobox", name="Darstellung", exact=True)
    appearance.select_option("dark")
    expect(platform_page.locator("html")).to_have_attribute("data-theme", "dark")
    assert platform_page.locator(".workspace-main .panel").first.evaluate("(el) => getComputedStyle(el).backgroundColor") != "rgb(255, 255, 255)"
    assert_contrast(platform_page, [".workspace-heading h1", ".workspace-heading p", ".workspace-sidebar nav a", ".workspace .panel h2", ".workspace .panel label", ".workspace .panel .primary", ".workspace-role-tag", ".workspace .badge"])
    platform_page.screenshot(path=output / "v3-dark-platform-desktop.png")
    appearance.select_option("light")
    platform_page.get_by_role("link", name="Funktionsverwaltung").click()
    skip_to_content(platform_page)
    expect(platform_page.get_by_role("heading", name="Funktionsverwaltung", exact=True)).to_be_visible()
    platform_page.get_by_label("Geltungsbereich").select_option("enterprise")
    platform_page.get_by_role("searchbox", name="Funktionen durchsuchen").fill("Smart Home")
    platform_page.get_by_role("checkbox", name="Smart Home").check()
    platform_page.get_by_role("button", name="Konfiguration speichern").click()
    expect(platform_page.get_by_text("Konfiguration gespeichert.")).to_be_visible()
    expect(platform_page.get_by_role("checkbox", name="Smart Home")).to_be_checked()
    platform_page.screenshot(path=output / "platform-policy-center.png")
    platform_page.get_by_role("link", name="Unternehmen", exact=True).click()
    setup = platform_page.locator("details.platform-create")
    setup.locator("summary").click()
    slug = "qa-browser-" + os.environ["TASKSERVICE_BROWSER_REQUEST"][:8]
    setup.get_by_label("Portaladresse", exact=False).fill(slug)
    setup.get_by_label("Unternehmensname").fill("Servicewerkstatt Browserprüfung")
    with platform_page.expect_response(lambda response: response.url.endswith("/platform/companies") and
        response.request.method == "POST") as creation:
        setup.get_by_role("button", name="Unternehmen anlegen").click()
    assert creation.value.status == 201, (creation.value.status, creation.value.text())
    company = platform_page.locator(".platform-detail-content")
    expect(company.get_by_role("heading", name="Erste Administration einladen")).to_be_visible()
    platform_page.get_by_role("link", name="Alle Unternehmen", exact=True).click()
    company_search = platform_page.get_by_role("searchbox", name="Unternehmen suchen")
    company_search.fill(slug)
    company_search.press("Enter")
    expect(platform_page.locator(".platform-directory li")).to_have_count(1)
    platform_page.get_by_label("Portalstatus").select_option("suspended")
    expect(platform_page.get_by_text("Keine passenden Unternehmen gefunden.")).to_be_visible()
    platform_page.get_by_role("button", name="Suche zurücksetzen").click()
    platform_page.get_by_role("link", name=re.compile("Servicewerkstatt Browserprüfung")).click()
    platform_page.get_by_role("link", name="Servicekatalog", exact=True).click()
    company.get_by_role("searchbox", name="Funktion suchen").fill("Wallbox")
    setting = company.get_by_role("combobox", name="Wallbox-Installation konfigurieren")
    expect(setting).to_have_value("default")
    with platform_page.expect_response(lambda r: r.url.endswith("/commands") and r.request.method == "POST") as feature:
        setting.select_option("enabled")
    assert feature.value.status == 200
    expect(setting).to_have_value("enabled")
    platform_page.screenshot(path=output / "platform-electrical-features.png")
    catalog = platform.request.get(origin + "/api/v1/tenants/" + slug + "/catalog")
    assert catalog.ok and any(service["id"] == "wallbox" for service in catalog.json())
    company.get_by_role("button", name="Formular bearbeiten · Wallbox-Installation").click()
    editor = company.locator("form.service-form-editor")
    editor.get_by_label("Hinweis für Kunden").fill("Bitte Einbauort nennen.")
    platform_page.get_by_role("combobox", name="Sprache").select_option("en")
    expect(platform_page.locator("html")).to_have_attribute("lang", "en")
    expect(company.get_by_role("combobox", name="Configure EV charger installation")).to_have_value("enabled")
    expect(editor.get_by_label("Customer instructions")).to_have_value("Bitte Einbauort nennen.")
    expect(editor.get_by_role("button", name="Save form")).to_be_visible()
    platform_page.get_by_role("combobox", name="Language").select_option("de")
    expect(platform_page.locator("html")).to_have_attribute("lang", "de")
    expect(editor.get_by_label("Hinweis für Kunden")).to_have_value("Bitte Einbauort nennen.")
    editor.get_by_role("button", name="Feld hinzufügen").click()
    editor.get_by_label("Frage", exact=True).fill("Stellplatz")
    editor.get_by_label("Pflichtfeld").check()
    with platform_page.expect_response(lambda r: r.url.endswith("/commands") and r.request.method == "POST") as saved_form:
        editor.get_by_role("button", name="Formular speichern").click()
    assert saved_form.value.ok
    # Validate branch lifecycle and translated server validation against the real isolated API.
    platform_page.get_by_role("combobox", name="Sprache").select_option("en")
    platform_page.get_by_role("link", name="Locations", exact=True).click()
    # Scope to the branch form's own controls, not company or service controls.
    company.get_by_label("New branch").fill("QA English Branch")
    with platform_page.expect_response(lambda r: r.url.endswith("/commands") and r.request.method == "POST") as branch_creation:
        company.get_by_role("button", name="Create branch", exact=True).click()
    assert branch_creation.value.status == 200
    expect(company.get_by_text("QA English Branch", exact=True)).to_be_visible()
    company.get_by_label("New branch").fill("QA English Branch")
    with platform_page.expect_response(lambda r: r.url.endswith("/commands") and r.request.method == "POST") as duplicate_branch:
        company.get_by_role("button", name="Create branch", exact=True).click()
    assert duplicate_branch.value.status == 409
    expect(company.get_by_text("This branch name is already in use.", exact=True)).to_be_visible()
    platform_page.get_by_role("combobox", name="Language").select_option("de")
    expect(company.get_by_role("heading", name="Standorte und Zuordnungen")).to_be_visible()
    platform_page.get_by_role("link", name="Branding", exact=True).click()
    sample_logo = b64decode("iVBORw0KGgoAAAANSUhEUgAAAAMAAAADCAYAAABWKLW/AAAAFUlEQVR4nGMUCZj9nwEKmBiQAAoHAEfNAgSbCjArAAAAAElFTkSuQmCC")
    company.get_by_role("region", name="Firmenlogo").get_by_label("Firmenlogo", exact=True).set_input_files({"name": "synthetic.png", "mimeType": "image/png", "buffer": sample_logo})
    expect(company.get_by_role("img", name="Logo von Servicewerkstatt Browserprüfung")).to_be_visible()
    with platform_page.expect_response(lambda r: r.url.endswith("/logo") and r.request.method == "POST") as publication:
        company.get_by_role("button", name="Logo veröffentlichen").click()
    assert publication.value.ok, publication.value.text()
    public = browser.new_page(ignore_https_errors=True, viewport={"width": 390, "height": 844})
    public.goto(origin + "/unternehmen/" + slug)
    logo = public.get_by_role("banner").get_by_role("img", name="Servicewerkstatt Browserprüfung", exact=True)
    expect(logo).to_be_visible()
    expect(logo).to_have_js_property("naturalWidth", 3)
    skip_to_content(public)
    assert public.evaluate("document.documentElement.scrollWidth <= innerWidth")
    public.screenshot(path=output / "company-logo-customer-390.png")
    public.get_by_role("button", name="Wallbox-Installation", exact=True).click()
    dialog = public.get_by_role("dialog")
    dialog.get_by_label("Titel deiner Anfrage").fill("Ladestation installieren")
    dialog.get_by_role("button", name="Weiter").click()
    expect(dialog.get_by_text("Bitte Einbauort nennen.")).to_be_visible()
    dialog.get_by_label("Dein Anliegen").fill("Ich möchte eine Wallbox installieren lassen.")
    dialog.get_by_role("button", name="Weiter").click()
    expect(dialog.get_by_label("Stellplatz (Pflichtfeld)")).to_be_focused()
    dialog.get_by_label("Stellplatz (Pflichtfeld)").fill("Tiefgarage")
    public.screenshot(path=output / "wallbox-service-form-mobile.png")
    dialog.get_by_role("button", name="Weiter").click()
    expect(dialog.get_by_text("Schritt 3 von 3")).to_be_visible()
    public.close()
    platform_page.get_by_role("link", name="Benutzer und Berechtigungen", exact=True).click()
    if company.get_by_role("button", name="Ersteinrichtung anzeigen").is_visible():
        company.get_by_role("button", name="Ersteinrichtung anzeigen").click()
    expect(company.get_by_role("button", name="Ersteinrichtung ausblenden")).to_have_attribute("aria-expanded", "true")
    platform_page.get_by_label("Name der Administration").fill("Test Administration")
    platform_page.get_by_label("E-Mail-Adresse der Administration").fill("browser-initial@example.invalid")
    with platform_page.expect_response(lambda r: r.url.endswith("/setup") and r.request.method == "POST") as onboarding:
        platform_page.get_by_role("button", name="Erste Einladung erstellen").click()
    assert onboarding.value.status == 201
    expect(platform_page.get_by_text("Die erste Einladung wartet auf Annahme.")).to_be_visible()
    platform_page.once("dialog", lambda dialog: dialog.accept())
    with platform_page.expect_response(lambda r: r.url.endswith("/revoke") and r.request.method == "POST") as revoke:
        platform_page.get_by_role("button", name="Erste Einladung widerrufen", exact=True).click()
    assert revoke.value.status == 204
    expect(platform_page.get_by_text("Erste Einladung widerrufen.")).to_be_visible()
    expect(platform_page.get_by_label("E-Mail-Adresse der Administration")).to_be_visible()
    # Invitations are audited in their own dedicated section, not appended below the company editor.
    platform_page.get_by_role("link", name="Änderungsprotokoll", exact=True).click()
    expect(platform_page.get_by_text("Erste Administration eingeladen", exact=True)).to_be_visible()
    platform_page.get_by_role("link", name="Unternehmen", exact=True).click()
    for width, height in portal_viewports:
        platform_page.set_viewport_size({"width": width, "height": height})
        assert platform_page.evaluate("document.documentElement.scrollWidth") <= width
        platform_page.screenshot(path=output / f"platform-companies-{width}.png")
        if width <= 800:
            platform_page.get_by_label("Bereich auswählen").select_option("overview")
        else:
            platform_page.get_by_role("link", name="Übersicht", exact=True).click()
        expect(platform_page.get_by_role("heading", name="Plattformübersicht")).to_be_visible()
        assert platform_page.evaluate("document.documentElement.scrollWidth") <= width
        platform_page.screenshot(path=output / f"platform-dashboard-{width}.png")
        if width <= 800:
            platform_page.get_by_label("Bereich auswählen").select_option("companies")
        else:
            platform_page.get_by_role("link", name="Unternehmen", exact=True).click()
        expect(platform_page.get_by_role("heading", name="Unternehmen", exact=True).first).to_be_visible()
    platform_page.goto(origin + "/plattform#companies")
    platform_page.get_by_role("link", name=re.compile("Werkstatt Nord")).click()
    platform_page.get_by_role("link", name="Tarif und Funktionen", exact=True).click()
    lab_company = platform_page.locator(".platform-detail-content")
    lab_company.get_by_role("searchbox", name="Funktion suchen").fill("Anlagenregister")
    flag = lab_company.get_by_role("combobox", name="Kunden- und Anlagenregister konfigurieren")
    flag.select_option("enabled")
    expect(flag).to_have_value("enabled")
    try:
        register = browser.new_context(viewport={"width":390,"height":844}, ignore_https_errors=True,
            extra_http_headers={"X-Test-Subject":"admin-a","X-Test-Mfa":"1"})
        rp = register.new_page()
        rp.goto(origin + "/unternehmen/lab/betrieb#register")
        area = rp.locator(".asset-register")
        rp.get_by_role("combobox",name="Sprache").select_option("en")
        expect(rp.get_by_role("button",name="Search workspace")).to_be_visible()
        expect(rp.get_by_role("heading",name="Customers and assets",exact=True)).to_be_visible()
        for label in ("Workshop Client", "Building A", "Panel 20"):
            area.get_by_role("button",name="Create",exact=True).click()
            area.get_by_label("Name",exact=True).fill(label)
            area.get_by_label("Reference / identifier").fill("TS-20")
            area.get_by_role("button",name="Save",exact=True).click()
            expect(area.get_by_role("heading",name=label,exact=True)).to_be_visible()
        expect(area.get_by_role("img", name="QR code for the protected equipment passport")).to_be_visible()
        assert rp.evaluate("document.documentElement.scrollWidth <= innerWidth")
        rp.screenshot(path=output / "register-passport-mobile.png")
        saved_url = rp.url
        rp.goto(origin + "/unternehmen/lab/betrieb")
        rp.goto(saved_url)
        expect(area.get_by_role("heading",name="Panel 20")).to_be_visible()
        area.get_by_role("link",name="Back to parent").click()
        expect(area.get_by_role("link",name="Panel 20",exact=False)).to_be_visible()
        rp.get_by_label("Choose section").select_option("dispatch")
        expect(rp.get_by_role("heading",name="Dispatch calendar",exact=True)).to_be_visible()
        rp.get_by_label("View",exact=True).select_option("week")
        expect(rp.get_by_label("Date",exact=True)).to_be_visible()
        register.close()
    finally:
        flag.select_option("default")
        expect(flag).to_have_value("default")
    platform.close()

    for role, route, heading in (
        ("admin-a", "betrieb", "Serviceübersicht"), ("tech-a", "technik", "Meine Einsätze"),
        ("customer-a", "konto", "Meine Anfragen"),
    ):
        for width, height in portal_viewports:
            headers = {"X-Test-Subject": role}
            if route == "betrieb":
                headers["X-Test-Mfa"] = "1"
            desk = browser.new_context(viewport={"width": width, "height": height}, ignore_https_errors=True,
                reduced_motion="reduce",
                extra_http_headers=headers)
            desk_page = desk.new_page()
            desk_page.goto(origin + "/unternehmen/lab/" + route, wait_until="domcontentloaded")
            expect(desk_page.get_by_role("heading", name=heading, exact=True)).to_be_visible()
            if width == 390:
                skip_to_content(desk_page)
            if width == 390:
                desk_page.get_by_role("combobox", name="Sprache").select_option("en")
                expect(desk_page.locator("html")).to_have_attribute("lang", "en")
                translated = {"betrieb":"Service overview","technik":"My jobs","konto":"My requests"}[route]
                expect(desk_page.get_by_role("heading", name=translated, exact=True)).to_be_visible()
                if route in ("betrieb","technik"):
                    expect(desk_page.get_by_label("Search requests")).to_be_visible()
                    expect(desk_page.get_by_label("Sort by")).to_be_visible()
                    for compact_width in (360, 390):
                        desk_page.set_viewport_size({"width": compact_width, "height": height})
                        search_box = desk_page.get_by_label("Search requests").bounding_box()
                        search_button = desk_page.locator(".workspace-filters").get_by_role("button", name="Search", exact=True).bounding_box()
                        assert search_box and search_button
                        assert search_box["x"] + search_box["width"] <= search_button["x"]
                        assert abs((search_box["y"] + search_box["height"]) - (search_button["y"] + search_button["height"])) <= 3
                        assert search_button["height"] >= 44
                        assert desk_page.evaluate("document.documentElement.scrollWidth") <= compact_width
                desk_page.get_by_role("combobox", name="Language").select_option("de")
                expect(desk_page.get_by_role("heading", name=heading, exact=True)).to_be_visible()
            expect(desk_page.get_by_role("link", name="Testvorgang", exact=False).first).to_be_visible()
            assert desk_page.evaluate("document.documentElement.scrollWidth") <= width
            if width == 1024:
                desk_page.emulate_media(color_scheme="dark")
                appearance = desk_page.get_by_role("combobox", name="Darstellung", exact=True)
                appearance.select_option("system")
                expect(desk_page.locator("html")).to_have_attribute("data-theme", "dark")
                desk_page.emulate_media(color_scheme="light")
                expect(desk_page.locator("html")).to_have_attribute("data-theme", "light")
            if width == 390:
                appearance = desk_page.get_by_role("combobox", name="Darstellung", exact=True)
                appearance.select_option("dark")
                expect(desk_page.locator("html")).to_have_attribute("data-theme", "dark")
                assert desk_page.evaluate("document.documentElement.scrollWidth") <= width
                assert_contrast(desk_page, [".workspace-heading h1", ".workspace-heading p", ".workspace-sidebar nav a", ".workspace .panel h2", ".workspace .panel label", ".workspace .panel .primary", ".workspace-role-tag", ".workspace .badge"])
                desk_page.screenshot(path=output / f"v3-dark-{route}-mobile.png")
                appearance.select_option("light")
                assert_contrast(desk_page, [".workspace-heading h1", ".workspace-heading p", ".workspace-sidebar nav a", ".workspace .panel h2", ".workspace .panel label", ".workspace .panel .primary", ".workspace-role-tag", ".workspace .badge"])
            if route == "betrieb":
                desk_page.get_by_label("Vorgang suchen").fill("Testvorgang")
                desk_page.get_by_role("button", name="Suchen", exact=True).click()
                expect(desk_page.get_by_role("link", name="Testvorgang", exact=False).first).to_be_visible()
                desk_page.get_by_label("Sortierung").select_option("title")
                expect(desk_page.get_by_role("table")).to_be_visible()
                desk_page.get_by_label("Vorgang suchen").clear()
                expect(desk_page.get_by_role("link", name="Testvorgang", exact=False).first).to_be_visible()
                if width == 1440:
                    desk_page.screenshot(path=output / "betrieb-overview-desktop.png")
                    desk_page.get_by_role("link", name="Team und Rechte", exact=True).click()
                    team = desk_page.locator("#team")
                    skip_to_content(desk_page)
                    expect(team).to_be_visible()
                    team.get_by_label("Name", exact=True).focus()
                    expect(team.get_by_label("Name", exact=True)).to_have_css("outline-width", "3px")
                    team.get_by_label("Name", exact=True).fill("Test Teammitglied")
                    team.get_by_label("Geschäftliche E-Mail-Adresse").fill("browser-staff@example.invalid")
                    with desk_page.expect_response(lambda r: r.url.endswith("/team/invitations") and r.request.method == "POST") as invite:
                        team.get_by_role("button", name="Einladung erstellen").click()
                    assert invite.value.status == 201
                    expect(team.get_by_text("Test Teammitglied", exact=True)).to_be_visible()
                    team.screenshot(path=output / "team-admin-desktop.png")
                    team.get_by_role("button", name="Widerrufen").click()
                    expect(team.get_by_text("Einladung widerrufen.", exact=True)).to_be_visible()
                    desk_page.evaluate("window.scrollTo(0, 0)")
            desk_page.screenshot(path=output / f"{route}-dashboard-{width}.png")
            desk.close()

    # A valid session of a different role must not expose another workspace shell.
    for actor, denied_route in (
        ("tech-a", "/unternehmen/lab/betrieb"),
        ("admin-a", "/unternehmen/lab/technik"),
        ("customer-a", "/unternehmen/lab/betrieb"),
        ("admin-a", "/plattform"),
    ):
        context = browser.new_context(viewport={"width": 390, "height": 844}, ignore_https_errors=True,
            extra_http_headers={"X-Test-Subject": actor, "X-Test-Mfa": "1"})
        denied_page = context.new_page()
        denied_page.goto(origin + denied_route, wait_until="domcontentloaded")
        expect(denied_page.get_by_role("heading", name="Kein Zugriff auf diesen Bereich")).to_be_visible()
        expect(denied_page.locator(".workspace-sidebar")).to_have_count(0)
        expect(denied_page.locator(".workspace-mobile-choose")).to_have_count(0)
        assert denied_page.evaluate("document.documentElement.scrollWidth") <= 390
        context.close()


    tabs = {"overview": "Überblick", "actions": "Bearbeiten", "report": "Arbeitsbericht",
            "invoices": "Rechnungen", "messages": "Nachrichten", "internal": "Interne Notizen",
            "timeline": "Verlauf"}

    def show_tab(page, tab):
        if page.viewport_size["width"] <= 780:
            page.get_by_label("Bereich des Servicevorgangs").select_option(tab)
        else:
            page.get_by_role("tab", name=tabs[tab], exact=True).click()

    def open_as(subject, privileged=False, mobile=False, tab="report"):
        headers = {"X-Test-Subject": subject}
        if privileged:
            headers["X-Test-Mfa"] = "1"
        context = browser.new_context(
            viewport={"width": 390, "height": 844} if mobile else {"width": 1366, "height": 900},
            ignore_https_errors=True,
            extra_http_headers=headers,
        )
        page = context.new_page()
        page.set_default_timeout(10000)
        workspace_path = path.replace("/lab/anfragen/", "/lab/betrieb/anfragen/") if privileged else (
            path.replace("/lab/anfragen/", "/lab/technik/anfragen/") if subject == "tech-a" else path
        )
        page.goto(origin + workspace_path, wait_until="domcontentloaded")
        show_tab(page, tab)
        panel = page.locator("section").filter(has=page.get_by_role("heading", name="Arbeitsbericht", exact=True))
        if tab == "report":
            expect(panel.get_by_role("heading")).to_be_visible()
        return context, page, panel


    # Capture each authorized request view from the synthetic fixture.
    for role, staff, allowed_tabs in (
        ("admin-a", True, ("overview", "actions", "report", "invoices", "messages", "internal", "timeline")),
        ("tech-a", False, ("overview", "actions", "report", "messages", "internal", "timeline")),
        ("customer-a", False, ("overview", "actions", "report", "invoices", "messages", "timeline")),
    ):
        for width, height in portal_viewports:
            headers = {"X-Test-Subject": role}
            if staff:
                headers["X-Test-Mfa"] = "1"
            context = browser.new_context(viewport={"width": width, "height": height},
                ignore_https_errors=True, extra_http_headers=headers)
            page = context.new_page()
            workspace_path = path.replace("/lab/anfragen/", "/lab/betrieb/anfragen/") if staff else (
                path.replace("/lab/anfragen/", "/lab/technik/anfragen/") if role == "tech-a" else path
            )
            page.goto(origin + workspace_path, wait_until="domcontentloaded")
            expect(page.locator(".request-workspace-title h1")).to_be_visible()
            if width >= 1024:
                first_tab = page.get_by_role("tab", name="Überblick", exact=True)
                last_tab = page.get_by_role("tab", name="Verlauf", exact=True)
                first_tab.focus()
                first_tab.press("End")
                expect(last_tab).to_be_focused()
                expect(last_tab).to_have_attribute("aria-selected", "true")
                last_tab.press("Home")
                expect(first_tab).to_be_focused()
                expect(first_tab).to_have_attribute("aria-selected", "true")
            for chosen in allowed_tabs:
                # Only verify authorized UI sections; a user cannot access internal notes
                # if the API has not granted that claim.
                available = page.locator("#ticket-tab-" + chosen)
                if available.count() == 0:
                    continue
                show_tab(page, chosen)
                expect(page.locator("#ticket-panel")).to_be_visible()
                assert page.evaluate("document.documentElement.scrollWidth") <= width, (role, chosen, width)
                page.screenshot(path=output / f"request-{role}-{chosen}-{width}.png", full_page=True)
            if role == "customer-a":
                assert page.locator("#ticket-tab-internal").count() == 0
            context.close()

    def send_request_command(page, action, button_name="Änderung speichern"):
        commands = page.locator("section").filter(has=page.get_by_role("heading", name="Vorgang bearbeiten", exact=True))
        commands.get_by_label("Aktion", exact=True).select_option(action)
        with page.expect_response(lambda r: r.url.endswith("/commands") and "/report/" not in r.url) as response:
            commands.get_by_role("button", name=button_name, exact=True).click()
        assert response.value.ok, (response.value.status, response.value.text())

    context, page, panel = open_as("admin-a", privileged=True, tab="actions")
    commands = page.locator("section").filter(has=page.get_by_role("heading", name="Vorgang bearbeiten", exact=True))
    commands.get_by_label("Aktion", exact=True).select_option("assign")
    picker = commands.get_by_role("combobox", name="Fachkraft")
    picker.fill("tech-a")
    expect(commands.get_by_role("option", name="tech-a", exact=True)).to_be_visible()
    picker.press("Enter")
    expect(picker).to_have_value("tech-a")
    assert commands.locator('[name="technicianId"]').input_value()
    commands.get_by_label("Aktion", exact=True).select_option("schedule")
    day = (datetime.now(ZoneInfo("Europe/Berlin")) + timedelta(days=4)).date()
    commands.get_by_label("Beginn (Berliner Zeit)").fill(f"{day}T09:00")
    commands.get_by_label("Ende (Berliner Zeit)").fill(f"{day}T10:00")
    commands.get_by_label("Hinweis für den Kunden").fill("Bitte den Eingang freihalten.")
    send_request_command(page, "schedule")
    show_tab(page, "overview")
    expect(page.get_by_text("Bitte den Eingang freihalten.", exact=True)).to_be_visible()
    page.goto(origin + "/unternehmen/lab/betrieb#dispatch")
    page.get_by_label("Datum", exact=True).fill(str(day))
    for mode in ("day", "week", "month"):
        page.get_by_label("Zeitraum").select_option(mode)
        expect(page.locator('.dispatch-calendar a[href$="' + os.environ["TASKSERVICE_BROWSER_REQUEST"] + '"]')).to_be_visible()
    page.get_by_label("Zeitraum").select_option("week")
    link = page.locator('.dispatch-calendar a[href$="' + os.environ["TASKSERVICE_BROWSER_REQUEST"] + '"]')
    card = link.locator("..")
    target = day + timedelta(days=-1 if day.weekday() == 6 else 1)
    card.drag_to(page.get_by_role("region", name=str(target), exact=True))
    move = page.get_by_role("dialog", name="Termin verschieben")
    expect(move.get_by_label("Neuer Beginn")).to_have_value(f"{target}T09:00")
    with page.expect_response(lambda r: r.url.endswith("/commands") and r.request.method == "POST") as saved_move:
        move.get_by_role("button", name="Termin verschieben").click()
    assert saved_move.value.ok, saved_move.value.text()
    expect(page.get_by_label("Datum", exact=True)).to_have_value(str(target))
    expect(page.get_by_role("region", name=str(target)).get_by_role("link")).to_be_visible()
    availability = page.locator("details.slot-availability")
    availability.locator(":scope > summary").press("Enter")
    expect(availability).to_have_attribute("open", "")
    availability.get_by_role("button", name="Belegung prüfen").click()
    expect(availability.locator("li").filter(has_text="tech-a")).to_contain_text("Bereits eingeplant")
    page.screenshot(path=output / "dispatch-calendar.png")
    for width in (390, 1366):
        page.set_viewport_size({"width": width, "height": 900})
        page.keyboard.press("Control+k")
        finder = page.get_by_role("dialog", name="Arbeitsbereich durchsuchen")
        finder.get_by_role("searchbox").fill("tech-a")
        hit = finder.get_by_role("link", name="tech-a", exact=True)
        expect(hit).to_be_visible()
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
        page.screenshot(path=output / f"workforce-search-{width}.png")
        if width == 390:
            page.keyboard.press("Escape")
            expect(page.get_by_role("button", name="Arbeitsbereich durchsuchen")).to_be_focused()
        else:
            hit.click()
            expect(page.locator(".staff-directory li")).to_have_count(1)
            expect(page.locator(".staff-directory")).to_contain_text("tech-a")
    context.close()

    context, page, panel = open_as("customer-a", mobile=True, tab="actions")
    send_request_command(page, "confirm_appointment", "Termin bestätigen")
    show_tab(page, "overview")
    expect(page.get_by_text("Bestätigt am", exact=False)).to_be_visible()
    page.locator("section").filter(has=page.get_by_role("heading", name="Einsatztermin", exact=True)).screenshot(
        path=output / "appointment-customer-mobile.png"
    )
    context.close()

    context, page, panel = open_as("tech-a", mobile=True, tab="actions")
    commands = page.locator("section").filter(has=page.get_by_role("heading", name="Vorgang bearbeiten", exact=True))
    commands.get_by_label("Aktion", exact=True).select_option("arrival")
    commands.get_by_label("Anfahrt").select_option("arrived")
    send_request_command(page, "arrival")
    show_tab(page, "overview")
    expect(page.get_by_text("Vor Ort", exact=True)).to_be_visible()
    show_tab(page, "actions")
    send_request_command(page, "start")
    show_tab(page, "report")
    panel = page.locator("section").filter(has=page.get_by_role("heading", name="Arbeitsbericht", exact=True))
    panel.get_by_label("Tätigkeit 1").fill("Gerät geprüft und Dichtung gewechselt")
    panel.get_by_label("Dauer in Minuten").fill("45")
    panel.get_by_label("Ergebnis").fill("Gerät funktioniert wieder.")
    panel.get_by_label("Material").fill("Eine Dichtung")
    assert page.evaluate("document.documentElement.scrollWidth") <= 390
    panel.screenshot(path=output / "report-technician-mobile.png")
    panel.get_by_role("button", name="Bericht einreichen").click()
    expect(panel.get_by_text("Zur Prüfung eingereicht", exact=False).first).to_be_visible()
    context.close()

    context, page, panel = open_as("report-reviewer", privileged=True)
    assert page.evaluate("document.documentElement.scrollWidth") <= 1366
    expect(panel.get_by_role("button", name="Bericht genehmigen")).to_be_enabled()
    panel.locator("summary").first.click()
    panel.screenshot(path=output / "report-review-desktop.png")
    with page.expect_response(lambda r: r.url.endswith("/report/commands") and r.request.method == "POST") as review:
        panel.get_by_role("button", name="Bericht genehmigen").click()
    assert review.value.ok, (review.value.status, review.value.text())
    expect(panel.get_by_text("Version 1 · Geprüft", exact=True).first).to_be_visible()
    context.close()

    context, page, panel = open_as("report-publisher", privileged=True)
    publish = panel.get_by_role("button", name="Für den Kunden veröffentlichen")
    deadline = monotonic() + 10
    while not publish.is_visible() and monotonic() < deadline:
        refresh = panel.get_by_role("button", name="Bericht aktualisieren")
        expect(refresh).to_be_visible()
        with page.expect_response(lambda r: r.url.endswith("/report")):
            refresh.click()
        sleep(0.25)
    expect(publish).to_be_enabled()
    with page.expect_response(lambda r: r.url.endswith("/report/commands") and r.request.method == "POST") as publication:
        publish.click()
    assert publication.value.ok, (publication.value.status, publication.value.text())
    expect(panel.get_by_text("Version 1 · Veröffentlicht", exact=True).first).to_be_visible()
    context.close()

    context, page, panel = open_as("customer-a", mobile=True)
    download = panel.get_by_role("link", name="Arbeitsbericht als PDF herunterladen")
    expect(download).to_be_visible()
    panel.screenshot(path=output / "report-customer-mobile.png")
    response = context.request.get(origin + download.get_attribute("href"))
    assert response.ok and response.body().startswith(b"%PDF-")
    assert response.headers["cache-control"] == "no-store"
    manifest_url = page.locator('link[rel="manifest"]').get_attribute("href")
    manifest = context.request.get(origin + manifest_url)
    assert manifest.ok and manifest.json()["start_url"] == "/unternehmen/lab"
    worker = context.request.get(origin + "/sw.js?version=4")
    assert worker.ok and worker.headers["cache-control"] == "no-store"
    assert b"taskservice-account-update" in worker.body()
    deadline = monotonic() + 8
    while not page.evaluate("navigator.serviceWorker.controller !== null") and monotonic() < deadline:
        sleep(0.2)
    if not page.evaluate("navigator.serviceWorker.controller !== null"):
        diagnostic = page.evaluate("""async () => {
            try {
                const registration = await navigator.serviceWorker.getRegistration();
                if (!registration) return 'No registration';
                return registration.active?.state ?? registration.installing?.state ?? 'Waiting';
            } catch (error) { return error.message; }
        }""")
        raise AssertionError(f"The TaskService service worker did not activate: {diagnostic}")
    assert page.evaluate("navigator.serviceWorker.controller.scriptURL") == worker.url
    context.set_offline(True)
    page.reload(wait_until="domcontentloaded")
    expect(page.get_by_role("heading", name="Keine Internetverbindung")).to_be_visible()
    cached = page.evaluate("""async () => {
        const entries = await Promise.all((await caches.keys()).map(async key => (await (await caches.open(key)).keys()).map(r => new URL(r.url).pathname)));
        return entries.flat();
    }""")
    assert "/offline.html" in cached
    assert not any(p.startswith(("/api/", "/unternehmen/", "/hubs/")) for p in cached)
    context.close()
    browser.close()

print("Appointment scheduling, customer confirmation, technician status, report review and customer download passed in browser.")
