"""lab/tests/tracing.spec.ts"""

import json
import os
import tempfile
import zipfile

from testsurfer import expect


def test_tracing_writes_a_trace_with_actions_screenshots_and_network(page, context):
    file = os.environ.get("KEEP_TRACE") or os.path.join(tempfile.mkdtemp(prefix="lab-trace-"), "trace.zip")
    context.tracing.start(screenshots=True)
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name="Load").click()
    expect(page.get_by_role("listitem")).to_have_count(3)
    context.tracing.stop(path=file)
    with zipfile.ZipFile(file) as z:
        files = {n: z.read(n).decode("utf-8", "replace") for n in z.namelist()}

    def get(suffix):
        return next((v for n, v in files.items() if n.endswith(suffix)), "")

    events = [json.loads(line) for line in get(".trace").splitlines() if line.strip()]
    assert events[0]["type"] == "context-options"
    assert any(e.get("type") == "before" and e.get("method") == "click" for e in events)
    assert any(e.get("type") == "screencast-frame" for e in events)
    assert "/api/items" in get(".network")
