"""lab/tests/har.spec.ts (recordHar, recordVideo) and screencast.spec.ts"""

import json
import os

from lab_server import origin, temp_dir

from testsurfer import expect


def is_webm(path):
    try:
        with open(path, "rb") as f:
            b = f.read()
    except OSError:
        return False
    return len(b) > 1000 and b[:4] == b"\x1a\x45\xdf\xa3"


def test_record_har_writes_the_exchanges_route_from_har_answers_from_them(browser):
    file = os.path.join(temp_dir("lab-har"), "items.har")
    base = origin()
    rec = browser.new_context(record_har_path=file, record_har_url_filter="**/api/**")
    p1 = rec.new_page()
    p1.goto(f"{base}/network/fetcher.html")
    p1.get_by_role("button", name="Load").click()
    expect(p1.get_by_role("listitem")).to_have_count(3)
    rec.close()
    with open(file) as f:
        har = json.load(f)
    entry = next(e for e in har["log"]["entries"] if e["request"]["url"].endswith("/api/items"))
    assert "alpha" in entry["response"]["content"].get("text", "")
    entry["response"]["content"]["text"] = json.dumps({"items": ["from", "the", "har", "file"]})
    with open(file, "w") as f:
        json.dump(har, f)

    ctx = browser.new_context()
    p2 = ctx.new_page()
    p2.route_from_har(file, url="**/api/**")
    p2.goto(f"{base}/network/fetcher.html")
    p2.get_by_role("button", name="Load").click()
    expect(p2.get_by_role("listitem")).to_have_count(4)
    ctx.close()


def test_record_video_writes_a_video_when_the_page_closes(browser):
    d = temp_dir("lab-video")
    ctx = browser.new_context(record_video_dir=d)
    page = ctx.new_page()
    page.goto(f"{origin()}/page/nav-a.html")
    page.wait_for_timeout(500)
    page.close()
    file = page.video.path()
    assert is_webm(file), file
    assert os.path.dirname(file) == d
    assert file.endswith(".webm")
    ctx.close()


def test_screencast_frames_a_video_and_annotations(page):
    file = os.path.join(temp_dir("lab-cast"), "cast.webm")
    frames = []
    page.goto("/actions/click.html")
    cast = page.screencast.start(path=file, on_frame=lambda f: frames.append(f))
    page.screencast.show_chapter("Clicking", description="one button", duration=300)
    overlay = page.screencast.show_overlay('<b id="note">note</b>')
    page.wait_for_timeout(600)
    overlay.dispose()
    cast.dispose()
    assert len(frames) > 0
    assert is_webm(file), file
