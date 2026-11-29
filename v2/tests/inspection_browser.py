"""Exercise real inspection UI against the disposable test tenant only."""
import os
import hashlib
import subprocess
from datetime import datetime, timedelta
from zoneinfo import ZoneInfo
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from contrast_checks import assert_contrast

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
assert origin.startswith("https://127.0.0.1:")
request_id = os.environ["TASKSERVICE_BROWSER_REQUEST"]
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)

with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"),
        args=["--no-sandbox", "--ignore-certificate-errors"])

    def open_as(subject, portal, mobile=False):
        context = browser.new_context(viewport={"width": 390 if mobile else 1366, "height": 900},
            ignore_https_errors=True, extra_http_headers={"X-Test-Subject": subject, "X-Test-Mfa": "1"})
        page = context.new_page()
        page.goto(f"{origin}/unternehmen/lab/{portal}/anfragen/{request_id}", wait_until="domcontentloaded")
        if mobile:
            page.get_by_role("combobox", name="Bereich des Servicevorgangs").select_option("inspection")
        else:
            page.get_by_role("tab", name="Elektroprüfung", exact=True).click()
        panel = page.locator(".inspection-panel")
        expect(panel.get_by_role("heading", name="Elektroprüfung")).to_be_visible()
        return context, page, panel

    register = browser.new_context(viewport={"width":1366,"height":900}, ignore_https_errors=True,
        extra_http_headers={"X-Test-Subject":"admin-a","X-Test-Mfa":"1"})
    rp = register.new_page()
    rp.goto(origin + "/unternehmen/lab/betrieb#qualifications", wait_until="domcontentloaded")
    qualifications = rp.locator(".qualification-register")
    expect(qualifications.get_by_role("heading", name="Qualifikationen und Prüfberechtigungen")).to_be_visible()
    rp.get_by_role("combobox", name="Sprache").select_option("en")
    qualifications.get_by_label("Search employees").fill("tech-a")
    member = qualifications.locator(".instrument-row").filter(has=rp.get_by_text("tech-a", exact=True))
    member.get_by_role("button", name="Edit qualification").click()
    form = qualifications.locator("form")
    expect(form.get_by_label("Periodic inspection", exact=True)).to_be_checked()
    expect(form.get_by_label("Document inspection", exact=True)).to_be_checked()
    form.get_by_label("Evidence / reference").fill("QUAL-BROWSER-018")
    form.get_by_role("button", name="Save", exact=True).click()
    expect(member.get_by_text("QUAL-BROWSER-018", exact=False)).to_be_visible()
    member.get_by_role("button", name="Qualification history").click()
    expect(qualifications.get_by_role("heading", name="Qualification history · tech-a")).to_be_visible()
    rp.get_by_role("combobox", name="Language").select_option("de")
    rp.goto(origin + "/unternehmen/lab/betrieb#instruments", wait_until="domcontentloaded")
    area = rp.locator(".instrument-register")
    expect(area.get_by_role("heading", name="Messgeräte und Kalibrierung")).to_be_visible()
    rp.get_by_role("combobox", name="Sprache").select_option("en")
    area.get_by_role("button", name="Register instrument").click()
    area.get_by_label("Test instrument", exact=True).fill("Browser QA meter")
    area.get_by_label("Serial number", exact=True).fill("QA-BROWSER-017")
    area.get_by_label("Calibration evidence / reference").fill("CAL-BROWSER-017")
    today = datetime.now(ZoneInfo("Europe/Berlin")).date()
    area.get_by_label("Calibrated on").fill(str(today - timedelta(days=5)))
    area.get_by_label("Valid until").fill(str(today + timedelta(days=30)))
    area.get_by_role("button", name="Save", exact=True).click()
    expect(area.get_by_text("Browser QA meter", exact=True)).to_be_visible()
    area.locator(".instrument-row").filter(has_text="Browser QA meter").get_by_role("button", name="Calibration history").click()
    expect(area.get_by_role("heading", name="Calibration history · QA-BROWSER-017")).to_be_visible()
    register.close()

    admin, page, panel = open_as("admin-a", "betrieb")
    panel.get_by_label("Anlage suchen").fill("Inspection QA asset")
    panel.get_by_label("Anlage", exact=True).select_option(label="Inspection QA asset · TEST-015")
    panel.get_by_label("Prüfart").select_option("periodic")
    panel.get_by_role("button", name="Prüfung anlegen").click()
    expect(panel.get_by_label("Messgerät", exact=True)).to_be_visible()
    admin.close()

    tech, page, panel = open_as("tech-a", "technik", mobile=True)
    page.get_by_role("combobox", name="Darstellung").select_option("dark")
    expect(page.locator("html")).to_have_attribute("data-theme", "dark")
    page.get_by_role("combobox", name="Sprache").select_option("en")
    expect(panel.get_by_role("heading", name="Electrical inspection")).to_be_visible()
    panel.get_by_label("Inspection basis / applicable requirements").fill("Synthetic browser test")
    panel.get_by_label("Search instruments").fill("QA-BROWSER-017")
    panel.get_by_label("Registered test instrument").select_option(label="Browser QA meter · QA-BROWSER-017")
    expect(panel.get_by_label("Test instrument", exact=True)).to_have_value("Browser QA meter")
    expect(panel.get_by_label("Instrument identifier / serial number")).to_have_value("QA-BROWSER-017")
    panel.get_by_role("button", name="Add measurement").click()
    panel.get_by_label("Quantity / measurement point").fill("Synthetic quantity")
    panel.get_by_label("Measured value").fill("1.25")
    panel.get_by_label("Unit", exact=True).fill("V")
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
    tech.close()

    reviewer, page, panel = open_as("report-reviewer", "betrieb")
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
    with page.expect_download() as download:
        archive.click()
    first_pdf = output / "inspection-original.pdf"
    download.value.save_as(first_pdf)
    original_hash = hashlib.sha256(first_pdf.read_bytes()).hexdigest()
    expect(panel.get_by_text("SHA-256: " + original_hash, exact=True)).to_be_visible()
    page.screenshot(path=output / "inspection-reviewed-desktop.png")
    reviewer.close()

    tech, page, panel = open_as("tech-a", "technik", mobile=True)
    panel.get_by_label("Durchgeführte Maßnahmen und Nachweise").fill("Synthetic correction evidence")
    panel.get_by_role("button", name="Maßnahmen dokumentieren").click()
    expect(panel.get_by_role("heading", name="Mängelbeseitigung · Maßnahmen dokumentiert")).to_be_visible()
    tech.close()

    reviewer, page, panel = open_as("report-reviewer", "betrieb")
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
        extracted = subprocess.check_output(["pdftotext", str(file), "-"], text=True)
        for term in ("Elektroprüfprotokoll", "NICHT BESTANDEN", "QA-BROWSER-017", "QUAL-BROWSER-018", "report-reviewer"):
            assert term in extracted, (term, file.name)
        if file == corrected_pdf:
            assert "Synthetic correction evidence" in extracted
        subprocess.run(["pdftoppm", "-f", "1", "-l", "1", "-scale-to", "1200", "-png", str(file), str(file.with_suffix(""))], check=True)
    expect(panel.get_by_label("Beurteilung durch die prüfende Person")).to_have_value("fail")
    reviewer.close()

    publisher = browser.new_context(viewport={"width":1366,"height":900}, ignore_https_errors=True,
        extra_http_headers={"X-Test-Subject":"report-publisher","X-Test-Mfa":"1"})
    publish_page = publisher.new_page()
    publish_page.goto(f"{origin}/unternehmen/lab/betrieb/anfragen/{request_id}", wait_until="domcontentloaded")
    publish_page.get_by_role("tab", name="Kundenprotokoll", exact=True).click()
    pub = publish_page.locator(".inspection-publication")
    expect(pub.get_by_role("heading", name="Prüfprotokolle für Kunden")).to_be_visible()
    with publish_page.expect_download() as download:
        pub.get_by_role("link", name="Kundenfassung zur Prüfung herunterladen").first.click()
    customer_pdf = output / "inspection-customer-preview.pdf"
    download.value.save_as(customer_pdf)
    extracted = subprocess.check_output(["pdftotext", str(customer_pdf), "-"], text=True)
    for term in ("Kundenfassung", "NICHT BESTANDEN", "QA-BROWSER-017", "Synthetic correction evidence"):
        assert term in extracted, term
    for private in ("QUAL-BROWSER-018", "CAL-BROWSER-017", "report-reviewer", "Synthetic independent review", "Synthetic review of corrective documentation"):
        assert private not in extracted, private
    pub.get_by_label("Begründung der Veröffentlichung / des Widerrufs").fill("Synthetic browser publication")
    pub.get_by_label("Ich habe die aktuelle Kundenfassung geprüft und bestätige die Weitergabe an das zugeordnete Kundenkonto.").check()
    publish_page.once("dialog", lambda dialog: dialog.accept())
    pub.get_by_role("button", name="Kundenfassung veröffentlichen").click()
    expect(pub.get_by_text("Veröffentlichte Kundenfassung", exact=False)).to_be_visible()

    cust = browser.new_context(viewport={"width":1366,"height":900}, ignore_https_errors=True,
        extra_http_headers={"X-Test-Subject":"customer-a"})
    cp = cust.new_page()
    cp.goto(f"{origin}/unternehmen/lab/anfragen/{request_id}", wait_until="domcontentloaded")
    cp.get_by_role("tab", name="Kundenprotokoll", exact=True).click()
    customer_area = cp.locator(".inspection-publication")
    expect(cp.get_by_role("tab", name="Elektroprüfung", exact=True)).to_have_count(0)
    with cp.expect_download() as download:
        customer_area.get_by_role("link", name="Kundenprotokoll herunterladen").click()
    delivered = output / "inspection-customer-delivered.pdf"
    download.value.save_as(delivered)
    assert delivered.read_bytes() == customer_pdf.read_bytes()
    pub.get_by_label("Begründung der Veröffentlichung / des Widerrufs").fill("Synthetic revocation")
    publish_page.once("dialog", lambda dialog: dialog.accept())
    pub.get_by_role("button", name="Kundenzugriff widerrufen").click()
    expect(pub.get_by_text("Keine Kundenfassung veröffentlicht.", exact=True)).to_be_visible()
    customer_area.get_by_role("button", name="Aktualisieren").click()
    expect(customer_area.get_by_role("link", name="Kundenprotokoll herunterladen")).to_have_count(0)
    expect(customer_area.get_by_text("Hier erscheint Ihr Prüfprotokoll, sobald es veröffentlicht wurde.")).to_be_visible()
    cust.close()
    publisher.close()

    planner = browser.new_context(viewport={"width":390,"height":844}, ignore_https_errors=True,
        extra_http_headers={"X-Test-Subject":"admin-a","X-Test-Mfa":"1"})
    plan_page = planner.new_page()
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
    planner.close()
    browser.close()
print("Inspection creation, dark mobile measurement entry and independent review passed.")
