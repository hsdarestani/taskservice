"""Run the synthetic connector, then exercise Super Admin ERP controls."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from playwright.sync_api import expect, sync_playwright

origin = os.environ["TASKSERVICE_BROWSER_BASE"]
if not origin.startswith("https://127.0.0.1:"):
    raise ValueError("The ERP browser acceptance requires the loopback test server.")
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)
sample = Path(__file__).resolve().parents[1] / "samples" / "ErpConnector" / "smoke.mjs"
with tempfile.TemporaryDirectory() as directory:
    certificate = Path(directory) / "fixture.pem"
    certificate.write_text(os.environ["TASKSERVICE_BROWSER_CERTIFICATE"], encoding="ascii")
    smoke = subprocess.run(["node", str(sample)], check=False, capture_output=True, text=True, timeout=30,
                           env={**os.environ, "NODE_EXTRA_CA_CERTS": str(certificate), "TASKSERVICE_ERP_BASE_URL": origin,
                                "TASKSERVICE_ERP_REGISTRATION_ONLY": "1"})
    if smoke.returncode:
        raise AssertionError(smoke.stderr)
    connector = json.loads(smoke.stdout)
    assert connector["result"] == "passed"

with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"), args=["--no-sandbox"])
    browser_test = browser.new_page(viewport={"width": 1440, "height": 1000}, ignore_https_errors=True,
                                    extra_http_headers={"X-Test-Subject": "platform-admin", "X-Test-Mfa": "1"})
    browser_test.on("dialog", lambda dialog: dialog.accept())
    browser_test.goto(origin + "/plattform#companies", wait_until="domcontentloaded")
    panel = browser_test.get_by_role("region", name="ERP-Registrierung")
    panel.get_by_label("ERP-Unternehmen").select_option(connector["companyId"])
    registered = panel.get_by_role("listitem").filter(has_text="synthetic-erp")
    expect(registered.get_by_text("Registriert", exact=True)).to_be_visible()
    expect(panel.get_by_text("/unternehmen/" + connector["slug"], exact=True)).to_be_visible()
    panel.screenshot(path=output / "erp-installation-registered.png")

    panel.get_by_label("ERP-Installationsreferenz").fill("browser-enrollment")
    panel.get_by_role("button", name="Registrierungscode erstellen", exact=True).click()
    expect(panel.get_by_label("Einmaliger Registrierungscode")).to_be_visible()
    panel.get_by_role("button", name="Code ausblenden", exact=True).click()
    pending = panel.get_by_role("listitem").filter(has_text="browser-enrollment")
    expect(pending.get_by_text("Nicht registriert", exact=True)).to_be_visible()
    expect(pending.get_by_role("button", name="Code widerrufen", exact=True)).to_be_visible()
    panel.screenshot(path=output / "erp-registration-code-status.png")
    pending.get_by_role("button", name="Code widerrufen", exact=True).click()
    expect(pending.get_by_role("button", name="Code widerrufen", exact=True)).to_have_count(0)

    panel.get_by_label("Begründung").fill("Synthetische Sperrprüfung")
    panel.get_by_role("button", name="Unternehmen sperren", exact=True).click()
    expect(panel.get_by_text("Unternehmen gesperrt", exact=True)).to_be_visible()
    expect(panel.get_by_role("button", name="Registrierungscode erstellen", exact=True)).to_have_count(0)
    registered.get_by_role("button", name="Installation widerrufen", exact=True).click()
    expect(registered.get_by_text("Widerrufen", exact=True)).to_be_visible()
    panel.screenshot(path=output / "erp-company-suspended-installation-revoked.png")
    panel.get_by_label("Begründung").fill("Synthetische Aktivierungsprüfung")
    panel.get_by_role("button", name="Unternehmen aktivieren", exact=True).click()
    expect(panel.get_by_text("Unternehmen aktiv", exact=True)).to_be_visible()
    browser.close()

print("Synthetic connector and Super Admin ERP browser checks passed.")
