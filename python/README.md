# testsurfer for Python

**Playwright-style end-to-end tests in Python, with no browser to download.**

Your tests drive the web view the OS already ships (Safari's engine on macOS, WebKitGTK on Linux, WebView2 on Windows) with real native input.

```sh
pip install testsurfer
```

```python
import re
from testsurfer import expect

def test_sign_in(page):
    page.goto("https://example.com/login")
    page.get_by_label("Email").fill("ada@example.com")
    page.get_by_role("button", name="Sign in").click()
    expect(page.get_by_role("heading", name="Dashboard")).to_be_visible()
    expect(page).to_have_url(re.compile("/dashboard$"))
```

The package's pytest plugin gives every test a fresh `page` and `context`, as pytest-playwright does. Locators wait and assertions retry, as in Playwright. A test behaves the same here as in testsurfer for Node and Rust.

[How it works and what it covers](https://github.com/frane/testsurfer/blob/main/docs/python.md) · Apache-2.0
