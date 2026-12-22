"""Customer discovery and an actual API-backed three-step guest submission."""
import base64
import os
from pathlib import Path
from uuid import uuid4

from playwright.sync_api import expect, sync_playwright
from contrast_checks import assert_contrast
from product_browser import verify_product_home

base = os.environ["TASKSERVICE_BROWSER_BASE"]
if not base.startswith(("https://localhost:", "https://127.0.0.1:")):
    raise ValueError("Run guest acceptance only against an isolated local site.")
tenant = os.environ.get("TASKSERVICE_BROWSER_TENANT", "lab")
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)
png = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+lpb8AAAAASUVORK5CYII=")

with sync_playwright() as playwright:
    browser = playwright.chromium.launch(
        executable_path=os.environ.get("TASKSERVICE_CHROMIUM"),
        args=["--no-sandbox", "--ignore-certificate-errors"],
    )
    verify_product_home(browser, base, tenant, output)
    # Simulate demo metadata only; real session, API and authentication checks remain intact.
    for width in (390, 1440):
        nav_page = browser.new_page(viewport={"width": width, "height": 900}, ignore_https_errors=True)
        def demo_metadata(route):
            response = route.fetch()
            body = response.json()
            body.update({"demo": True, "demoTenant": tenant})
            route.fulfill(response=response, json=body)
        nav_page.route("**/api/v1/session", demo_metadata)
        nav_page.goto(f"{base}/#demo", wait_until="domcontentloaded")
        nav = nav_page.locator(".product-demo-links")
        expect(nav.get_by_role("link")).to_have_count(4)
        expect(nav.get_by_role("link", name="Kundenportal", exact=False)).to_have_attribute("href", "/demo#rolle-standalone-customer")
        assert nav_page.evaluate("document.documentElement.scrollWidth <= innerWidth")
        nav_page.goto(f"{base}/plattform", wait_until="domcontentloaded")
        expect(nav_page.get_by_role("heading", name="Im Arbeitsbereich anmelden")).to_be_visible()
        expect(nav_page.locator(".workspace-sidebar")).to_have_count(0)
        nav_page.get_by_role("button", name="Rollenanmeldung").click()
        nav = nav_page.get_by_role("navigation", name="Demo · Arbeitsbereich wählen")
        expect(nav.get_by_role("link", name="Unternehmensverwaltung", exact=False)).to_have_attribute("href", f"/unternehmen/{tenant}/betrieb")
        nav.get_by_role("link", name="Unternehmensverwaltung", exact=False).click()
        expect(nav_page.get_by_role("heading", name="Im Arbeitsbereich anmelden")).to_be_visible()
        expect(nav_page.locator(".workspace-sidebar")).to_have_count(0)
        assert nav_page.evaluate("document.documentElement.scrollWidth <= innerWidth")
        nav_page.goto(f"{base}/unternehmen/{tenant}", wait_until="domcontentloaded")
        expect(nav_page.get_by_role("heading", name="Elektroservice anfragen")).to_be_visible()
        expect(nav_page.get_by_role("navigation", name="Demo · Arbeitsbereich wählen")).to_have_count(0)
        expect(nav_page.get_by_role("link", name="Demo-Übersicht")).to_have_attribute("href", "/demo")
        nav_page.close()
    for width, height in ((360, 780), (390, 844), (430, 932), (768, 1024), (1024, 768), (1440, 900), (1920, 1080)):
        page = browser.new_page(viewport={"width": width, "height": height}, ignore_https_errors=True)
        page.goto(f"{base}/unternehmen/{tenant}", wait_until="domcontentloaded")
        expect(page.get_by_role("heading", name="Elektroservice anfragen")).to_be_visible()
        hero = page.locator(".discovery-hero-image img")
        expect(hero).to_have_attribute("src", "/services/electric-hero-800.webp")
        assert hero.evaluate("async el => (await createImageBitmap(await (await fetch(el.currentSrc)).blob())).width >= 800")
        tiles = page.locator(".service-tile")
        expect(tiles).to_have_count(4)
        page.evaluate("""async () => {
            await Promise.all([...document.images].map(image => {
                image.loading = 'eager';
                return image.decode();
            }));
        }""")
        assert page.evaluate("document.documentElement.scrollWidth") <= width
        assert_contrast(page, [".discovery-hero h1", ".discovery-hero-copy > p", ".discovery-hero-actions .primary", ".discovery-explore-link", ".service-tile span", ".customer-benefits p", ".customer-links a", ".theme-control select"])
        page.screenshot(path=output / f"v2-home-{width}.png", full_page=True)
        if width in (390, 1440):
            appearance = page.get_by_role("combobox", name="Darstellung", exact=True)
            expect(appearance).to_have_value("system")
            page.emulate_media(color_scheme="dark", reduced_motion="reduce")
            expect(page.locator("html")).to_have_attribute("data-theme", "dark")
            assert page.evaluate("getComputedStyle(document.documentElement).colorScheme") == "dark"
            expect(page.locator(".customer-header")).to_have_css("background-color", "rgba(19, 30, 49, 0.85)")
            expect(page.locator(".customer-header")).to_have_css("backdrop-filter", "blur(22px) saturate(1.2)")
            appearance.select_option("light")
            expect(page.locator("html")).to_have_attribute("data-theme", "light")
            expect(page.locator(".customer-header")).to_have_css("background-color", "rgba(255, 255, 255, 0.85)")
            expect(page.locator(".customer-header")).to_have_css("backdrop-filter", "blur(22px) saturate(1.2)")
            appearance.select_option("dark")
            page.reload(wait_until="domcontentloaded")
            expect(appearance).to_have_value("dark")
            expect(page.locator("html")).to_have_attribute("data-theme", "dark")
            assert page.evaluate("document.documentElement.scrollWidth") <= width
            assert_contrast(page, [".discovery-hero h1", ".discovery-hero-copy > p", ".discovery-hero-actions .primary", ".discovery-explore-link", ".service-tile span", ".customer-benefits p", ".customer-links a", ".theme-control select"])
            page.screenshot(path=output / f"v3-dark-home-{width}.png", full_page=True)
            page.get_by_role("button", name="Elektroinstallation", exact=True).click()
            expect(page.get_by_role("dialog")).to_be_visible()
            assert page.get_by_role("dialog").evaluate("(el) => getComputedStyle(el).backgroundColor") != "rgb(255, 255, 255)"
            assert_contrast(page, [".request-dialog h2", ".request-dialog label", ".request-dialog input:not([type=checkbox])", ".request-dialog button.primary"])
            page.screenshot(path=output / f"v3-dark-wizard-{width}.png")
            page.keyboard.press("Escape")
            expect(page.get_by_role("dialog")).to_have_count(0)
            appearance.select_option("light")
            page.emulate_media(color_scheme="light", reduced_motion="no-preference")
        if width == 390:
            page.get_by_role("combobox", name="Sprache").select_option("en")
            expect(page.locator("html")).to_have_attribute("lang", "en")
            expect(page.get_by_role("heading", name="Request electrical service")).to_be_visible()
            page.get_by_role("searchbox", name="Search services").fill("Electrical installation")
            expect(tiles).to_have_count(1)
            page.get_by_role("button", name="Electrical installation", exact=True).click()
            dialog = page.get_by_role("dialog")
            expect(dialog.get_by_role("heading", name="What needs to be done?")).to_be_visible()
            dialog.get_by_label("Request title").fill("English test draft")
            dialog.get_by_role("button", name="Next").click()
            expect(dialog.get_by_label("Your request")).to_be_visible()
            dialog.get_by_role("button", name="Back").click()
            expect(dialog.get_by_label("Request title")).to_have_value("English test draft")
            page.keyboard.press("Escape")
            expect(dialog).to_have_count(0)
            page.get_by_role("combobox", name="Language").select_option("de")
            expect(page.locator("html")).to_have_attribute("lang", "de")
            page.get_by_role("button", name="Suche zurücksetzen").click()
            expect(tiles).to_have_count(4)
        search = page.get_by_role("searchbox", name="Service suchen")
        search.fill("Steckdose")
        expect(tiles).to_have_count(1)
        expect(tiles.first).to_have_text("Elektroinstallation")
        search.fill("Suchbegriff ohne Treffer")
        expect(page.get_by_text("wurde kein Service gefunden", exact=False)).to_be_visible()
        page.get_by_role("button", name="Suche zurücksetzen").click()
        expect(tiles).to_have_count(4)

        entry = page.get_by_role("button", name="Elektroinstallation", exact=True)
        entry.focus()
        entry.press("Enter")
        dialog = page.get_by_role("dialog")
        expect(dialog.get_by_role("heading", name="Was muss erledigt werden?")).to_be_focused()
        page.keyboard.press("Escape")
        expect(dialog).to_have_count(0)
        expect(entry).to_be_focused()
        entry.click()
        expect(dialog.get_by_role("heading", name="Was muss erledigt werden?")).to_be_visible()
        expect(dialog.get_by_role("radio", name="Elektroinstallation")).to_be_checked()
        page.screenshot(path=output / f"v2-wizard-{width}.png")
        dialog.get_by_role("button", name="Weiter").click()
        expect(dialog.get_by_text("Schritt 1 von 3", exact=True)).to_be_visible()

        subject = f"Prüfanfrage {uuid4().hex[:8]}"
        dialog.get_by_label("Titel deiner Anfrage").fill(subject)
        dialog.get_by_role("button", name="Weiter").click()
        expect(dialog.get_by_text("Schritt 2 von 3", exact=True)).to_be_visible()
        dialog.get_by_label("Dein Anliegen").fill("Synthetische Anfrage zur Prüfung des Bilderuploads.")
        dialog.get_by_label("Fotos auswählen").set_input_files({"name": "test.txt", "mimeType": "text/plain", "buffer": b"synthetic"})
        expect(dialog.get_by_role("alert")).to_contain_text("Bis zu 3 Fotos")
        dialog.get_by_label("Fotos auswählen").set_input_files({"name": "Testfoto.png", "mimeType": "image/png", "buffer": png})
        expect(dialog.get_by_text("Testfoto.png", exact=False)).to_be_visible()
        dialog.get_by_role("button", name="Zurück").click()
        expect(dialog.get_by_label("Titel deiner Anfrage")).to_have_value(subject)
        dialog.get_by_role("button", name="Weiter").click()
        expect(dialog.get_by_text("Testfoto.png", exact=False)).to_be_visible()
        dialog.get_by_role("button", name="Weiter").click()
        expect(dialog.get_by_text("Schritt 3 von 3", exact=True)).to_be_visible()
        dialog.get_by_label("Vor- und Nachname").fill("Test Kunde")
        dialog.get_by_label("Telefonnummer").fill("+49 123456789")
        dialog.get_by_label("E-Mail-Adresse").fill("qa@example.invalid")
        dialog.get_by_role("checkbox").check()
        with page.expect_response(lambda r: r.url.endswith("/requests") and r.request.method == "POST") as hit:
            dialog.get_by_role("button", name="Anfrage absenden").click()
        assert hit.value.status == 201, (hit.value.status, hit.value.text())
        assert hit.value.request.post_data_json["photos"][0]["mime"] == "image/png"
        expect(dialog.get_by_role("heading", name="Deine Anfrage ist eingegangen.")).to_be_visible()

        # TaskService One: unauthenticated visitors never see privileged menus or forms.
        for forbidden in ("/plattform", f"/unternehmen/{tenant}/betrieb", f"/unternehmen/{tenant}/technik"):
            page.goto(base + forbidden, wait_until="domcontentloaded")
            expect(page.get_by_role("heading", name="Im Arbeitsbereich anmelden")).to_be_visible()
            expect(page.locator(".workspace-sidebar")).to_have_count(0)
            expect(page.locator(".workspace-signout")).to_have_count(0)
            expect(page.locator(".demo-bar nav")).to_have_count(0)
            assert page.evaluate("document.documentElement.scrollWidth") <= width
            name = forbidden.strip("/").replace("/", "-")
            page.screenshot(path=output / f"v2-access-{name}-{width}.png", full_page=True)
        page.close()
    browser.close()
print("Service catalog, search, three wizard steps, validation and photo submission passed at all seven configured viewport widths.")
