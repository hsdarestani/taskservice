"""Exercise a verified public alias against an isolated HTTPS loopback fixture."""
import os
import re
import ssl
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import build_opener, HTTPRedirectHandler, HTTPSHandler, ProxyHandler, Request

from playwright.sync_api import expect, sync_playwright

fixture = urlsplit(os.environ["TASKSERVICE_BROWSER_BASE"])
assert fixture.scheme == "https" and fixture.hostname == "127.0.0.1" and fixture.port
alias = "electrician.example.test"
canonical = "canonical.example.test"
output = Path(os.environ.get("TASKSERVICE_BROWSER_OUTPUT", "."))
output.mkdir(parents=True, exist_ok=True)


class PreserveRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


transport = build_opener(ProxyHandler({}), PreserveRedirect(),
    HTTPSHandler(context=ssl._create_unverified_context()))


def loopback(route):
    request = route.request
    target = urlsplit(request.url)
    assert target.hostname in (alias, canonical) and target.scheme == "https"
    url = f"https://127.0.0.1:{fixture.port}{target.path or '/'}"
    if target.query:
        url += "?" + target.query
    forwarded = Request(url, method=request.method, headers={"Host": target.hostname})
    try:
        response = transport.open(forwarded, timeout=10)
    except HTTPError as error:
        response = error
    with response:
        headers = {key: value for key, value in response.headers.items()
            if key.lower() not in ("content-length", "transfer-encoding", "connection")}
        route.fulfill(status=response.status, headers=headers, body=response.read())


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(executable_path=os.environ.get("TASKSERVICE_CHROMIUM"),
        args=["--no-sandbox"])
    page = browser.new_page(viewport={"width": 390, "height": 844}, ignore_https_errors=True, locale="de-DE")
    page.route(re.compile(r"^https://(?:electrician|canonical)\.example\.test/"), loopback)
    page.goto(f"https://{alias}/unternehmen/lab", wait_until="domcontentloaded")
    expect(page).to_have_url(f"https://{alias}/unternehmen/lab")
    expect(page.get_by_role("heading", name="Elektroservice anfragen")).to_be_visible()
    expect(page.get_by_role("button", name="Elektroinstallation", exact=True)).to_be_visible()
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    page.screenshot(path=output / "tenant-alias-public-390.png")
    account = page.get_by_role("navigation", name="Mobile Kundennavigation").get_by_role("link", name="Mein Konto")
    expect(account).to_be_visible()
    page.get_by_role("button", name="Elektroinstallation", exact=True).click()
    expect(page).to_have_url(f"https://{canonical}/unternehmen/lab?anfrage=neu&service=installation")
    expect(page.get_by_role("dialog").get_by_role("radio", name="Elektroinstallation")).to_be_checked()
    response = page.goto(f"https://{alias}/unternehmen/other")
    assert response and response.status == 404
    browser.close()
