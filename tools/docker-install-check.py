"""Signs in to a running OpenBook the way a browser does, for tools/test-docker-install.sh (CI, Linux).

  python3 tools/docker-install-check.py setup <address> <setup code> <username> <password>
  python3 tools/docker-install-check.py login <address> <username> <password> [<page> <text that must be on it>]...

A text that starts with ! must not be on the page.

Exits 1, saying what went wrong, when setting up or signing in fails or a page lacks its text.
"""
import html
import http.cookiejar
import re
import sys
import urllib.parse
import urllib.request


class Browser:
    def __init__(self, address):
        self.address = address.rstrip('/')
        jar = http.cookiejar.CookieJar()
        # The runner's own proxy settings must not catch localhost.
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar), urllib.request.ProxyHandler({}))

    def get(self, path):
        with self.opener.open(self.address + path, timeout=300) as answer:
            return answer.geturl(), answer.read().decode()

    def post(self, path, fields):
        request = urllib.request.Request(self.address + path, data=urllib.parse.urlencode(fields).encode())
        with self.opener.open(request, timeout=300) as answer:
            return answer.geturl(), answer.read().decode()

    @staticmethod
    def token(page):
        found = re.search(r'name="__RequestVerificationToken" value="([^"]+)"', page)
        if not found:
            fail('The page has no form token.')
        return html.unescape(found.group(1))


def fail(message):
    print(message)
    sys.exit(1)


def setup(address, code, username, password):
    browser = Browser(address)
    _, page = browser.get('/setup?code=' + code)
    url, page = browser.post('/setup?code=' + code, {
        '_handler': 'setup', '__RequestVerificationToken': Browser.token(page), 'Input.SetupCode': code,
        'Input.CompanyName': 'Install Check Co', 'Input.BusinessType': 'SoleProprietorship', 'Input.HomeCurrency': 'USD',
        'Input.FiscalYearStartMonth': '1', 'Input.Username': username, 'Input.Password': password,
        'Input.ConfirmPassword': password})
    if '/setup' in urllib.parse.urlparse(url).path:
        fail('Setting up the company failed; the setup page came back.')
    print('Set up the company.')


def login(address, username, password, checks):
    browser = Browser(address)
    _, page = browser.get('/login')
    url, page = browser.post('/login', {
        '_handler': 'login', '__RequestVerificationToken': Browser.token(page), 'Input.Username': username,
        'Input.Password': password})
    if '/login' in urllib.parse.urlparse(url).path:
        fail(f'Signing in as {username} failed.')
    print(f'Signed in as {username}.')
    for path, text in zip(checks[::2], checks[1::2]):
        page = html.unescape(browser.get(path)[1])
        if text.startswith('!'):
            if text[1:] in page:
                fail(f'{path} says "{text[1:]}".')
            print(f'{path} doesn\'t say "{text[1:]}".')
        elif text not in page:
            fail(f'{path} doesn\'t say "{text}".')
        else:
            print(f'{path} says "{text}".')


if __name__ == '__main__':
    if len(sys.argv) == 6 and sys.argv[1] == 'setup':
        setup(*sys.argv[2:])
    elif len(sys.argv) >= 5 and sys.argv[1] == 'login' and len(sys.argv) % 2 == 1:
        login(sys.argv[2], sys.argv[3], sys.argv[4], sys.argv[5:])
    else:
        fail(__doc__)
