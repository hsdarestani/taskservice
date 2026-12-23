"""Browser acceptance for the real native presentation launcher on disposable PostgreSQL."""
import hashlib
import hmac
import os
from pathlib import Path
import struct
import time

from playwright.sync_api import expect, sync_playwright

from product_design_matrix import capture_matrix

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
if not origin.startswith("https://127.0.0.1:"):
    raise ValueError("This test requires the disposable loopback environment.")
output = Path(os.environ["TASKSERVICE_BROWSER_OUTPUT"])
output.mkdir(parents=True, exist_ok=True)


def code():
    secret = bytes.fromhex(os.environ["DEMO_PLATFORM_TOTP"])
    digest = hmac.new(secret, struct.pack(">Q", int(time.time()) // 30), hashlib.sha1).digest()
    offset = digest[-1] & 15
    value = struct.unpack(">I", digest[offset:offset + 4])[0] & 0x7fffffff
    return f"{value % 1000000:06d}"


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"),
                                         args=["--no-sandbox"])
    page = browser.new_page(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True)
    page.goto(origin + "/demo")
    expect(page.get_by_role("heading", name="TaskService live erleben")).to_be_visible()
    expect(page.get_by_role("button", name="Unternehmensverwaltung öffnen", exact=True)).to_have_count(0)
    page.get_by_role("button", name="25 Minuten").click()
    expect(page.locator(".presentation-steps li")).to_have_count(12)
    expect(page.get_by_role("progressbar")).to_have_attribute("max", "25")
    page.get_by_role("button", name="Weiter", exact=True).click()
    expect(page.get_by_role("heading", name="Plattformverwaltung zeigen")).to_be_visible()
    expect(page.get_by_role("progressbar")).to_have_attribute("value", "3")
    page.get_by_role("button", name="10 Minuten").click()
    expect(page.locator(".presentation-steps li")).to_have_count(9)
    expect(page.get_by_role("progressbar")).to_have_attribute("max", "10")
    page.get_by_role("combobox", name="Sprache").select_option("en")
    expect(page.get_by_role("heading", name="Explore TaskService live")).to_be_visible()
    expect(page.get_by_role("button", name="25 minutes")).to_be_visible()
    page.get_by_role("combobox", name="Language").select_option("de")
    page.get_by_label("Darstellung").select_option("dark")
    page.set_viewport_size({"width": 390, "height": 844})
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    page.evaluate("window.scrollTo(0, 0)")
    page.screenshot(path=output / "commercial-demo-mobile-dark.png")
    page.get_by_label("Darstellung").select_option("light")
    page.set_viewport_size({"width": 1440, "height": 1000})
    page.get_by_role("link", name="Als Präsentator anmelden").click()
    expect(page.get_by_label("Code aus der Authenticator-App")).to_be_visible()
    capture_matrix(page, output, "platform-sign-in")
    page.get_by_label("E-Mail-Adresse").fill(os.environ["DEMO_PLATFORM_EMAIL"])
    page.get_by_label("Passwort", exact=True).fill(os.environ["DEMO_PLATFORM_PASSWORD"])
    page.get_by_label("Code aus der Authenticator-App").fill(code())
    page.get_by_role("button", name="Anmelden", exact=True).click()
    expect(page.get_by_role("button", name="Unternehmensverwaltung öffnen", exact=True)).to_be_visible()
    capture_matrix(page, output, "showroom")
    page.screenshot(path=output / "commercial-demo-presenter.png")

    # The disposable native fixture has only Standalone roles. Exercise the
    # hosted two-edition layout using browser-only metadata augmentation.
    # No extra role is entered and no server permissions are changed.
    def both_editions(route):
        response = route.fetch()
        assert response.ok
        data = response.json()
        data["erp"] = "erp-smoke-0123456789ab"
        route.fulfill(response=response, json=data)

    def six_role_layout(route):
        response = route.fetch()
        assert response.ok
        data = response.json()
        data["roles"] = sorted(set(data["roles"]) | {"erp-admin", "erp-customer", "erp-prospect"})
        route.fulfill(response=response, json=data)

    page.route("**/api/v1/demo", both_editions)
    page.route("**/api/v1/platform/demo", six_role_layout)
    page.reload()
    expect(page.get_by_role("button", name="ERP-Unternehmensverwaltung öffnen", exact=True)).to_be_visible()
    for mode in ("light", "dark"):
        page.get_by_label("Darstellung", exact=True).select_option(mode)
        expect(page.locator("html")).to_have_attribute("data-theme", mode)
        for width in (360, 390):
            page.set_viewport_size({"width": width, "height": 844})
            page.evaluate("document.fonts.ready")
            assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), ("two-edition-showroom", mode, width)
            assert page.get_by_role("button", name="ERP-Unternehmensverwaltung öffnen", exact=True).is_visible()
            assert page.get_by_role("link", name="Registrierung für Bestandskunden", exact=False).is_visible()
            page.screenshot(path=output / f"commercial-two-editions-{mode}-{width}.png", full_page=True, animations="disabled")
    page.unroute("**/api/v1/demo", both_editions)
    page.unroute("**/api/v1/platform/demo", six_role_layout)
    page.set_viewport_size({"width": 1440, "height": 1000})
    page.get_by_label("Darstellung", exact=True).select_option("light")
    page.reload()
    expect(page.get_by_role("button", name="Unternehmensverwaltung öffnen", exact=True)).to_be_visible()

    page.get_by_role("link", name="Plattformverwaltung öffnen").click()
    page.get_by_role("link", name="Unternehmen", exact=True).click()
    directory = page.locator(".platform-directory")
    expect(directory.get_by_text("Werkstatt Nord", exact=True)).to_be_visible()
    expect(directory.get_by_text("Werkstatt Süd", exact=True)).to_have_count(0)
    page.get_by_label("Interne Testportale einblenden").check()
    expect(directory.get_by_text("Werkstatt Süd", exact=True)).to_be_visible()
    directory.get_by_text("Werkstatt Nord", exact=True).click()
    expect(page.get_by_role("heading", name="Werkstatt Nord")).to_be_visible()
    settings = page.get_by_role("navigation", name="Unternehmenseinstellungen")
    expect(settings.get_by_role("link")).to_have_count(12)
    settings.get_by_role("link", name="Unternehmensprofil").click()
    page.get_by_label("Unternehmensname").fill("Nordlicht Elektrotechnik")
    page.get_by_role("button", name="Marke ändern").click()
    expect(page.get_by_role("heading", name="Nordlicht Elektrotechnik")).to_be_visible()
    expect(page.get_by_role("status").filter(has_text="Änderung gespeichert.")).to_be_visible()
    page.reload()
    expect(page.get_by_label("Unternehmensname")).to_have_value("Nordlicht Elektrotechnik")
    capture_matrix(page, output, "company-profile")
    page.screenshot(path=output / "commercial-company-profile.png")
    page.get_by_label("Darstellung").select_option("dark")
    page.set_viewport_size({"width": 390, "height": 844})
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    expect(page.get_by_role("combobox", name="Unternehmenseinstellungen", exact=True)).to_have_value("profil")
    page.screenshot(path=output / "commercial-company-profile-mobile-dark.png")
    page.get_by_label("Darstellung").select_option("light")
    page.set_viewport_size({"width": 1440, "height": 1000})

    page.get_by_role("link", name="Demo-Übersicht").click()
    page.get_by_role("button", name="Unternehmensverwaltung öffnen", exact=True).click()
    expect(page.get_by_role("navigation", name="Arbeitsbereiche")).to_be_visible()
    expect(page.get_by_role("link", name="Prüfung der Unterverteilung im Lager", exact=True)).to_be_visible()
    capture_matrix(page, output, "standalone-admin")
    page.screenshot(path=output / "commercial-standalone-admin.png")
    page.get_by_role("link", name="Prüfung der Unterverteilung im Lager", exact=True).click()
    expect(page.get_by_role("heading", name="Prüfung der Unterverteilung im Lager")).to_be_visible()
    capture_matrix(page, output, "standalone-request")
    blocked = page.request.get(origin + "/api/v1/tenants/other?session=demo-workforce")
    assert blocked.status == 403
    page.get_by_role("link", name="Demo-Übersicht").click()
    page.get_by_role("button", name="Technik öffnen", exact=True).click()
    expect(page.get_by_role("link", name="Einsätze", exact=True)).to_be_visible()
    expect(page.locator(".technician-cards").get_by_role("link", name="Prüfung der Unterverteilung im Lager", exact=False)).to_be_visible()
    capture_matrix(page, output, "standalone-technician")
    page.screenshot(path=output / "commercial-standalone-technician.png")
    page.get_by_role("link", name="Demo-Übersicht").click()
    page.get_by_role("button", name="Kundenportal öffnen", exact=True).click()
    expect(page.get_by_role("heading", name="Meine Anfragen")).to_be_visible()
    expect(page.locator(".request-cards").get_by_role("link", name="Prüfung der Unterverteilung im Lager", exact=False)).to_be_visible()
    capture_matrix(page, output, "standalone-customer")
    page.screenshot(path=output / "commercial-standalone-customer.png")
    page.get_by_role("button", name="Abmelden").click()
    expect(page.get_by_role("button", name="Unternehmensverwaltung öffnen", exact=True)).to_be_visible()
    page.get_by_role("link", name="Plattformverwaltung öffnen").click()
    expect(page.get_by_role("heading", name="Plattformübersicht")).to_be_visible()
    expect(page.locator(".ui-metrics").get_by_text("Aktive Portale")).to_be_visible()
    capture_matrix(page, output, "platform-overview")
    page.screenshot(path=output / "commercial-platform-overview.png")
    browser.close()
