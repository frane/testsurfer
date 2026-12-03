"""to_have_screenshot and match_snapshot, as test/screenshot.test.ts checks
them for Node: a missing baseline is written and fails, the same page
then matches, and a changed page fails with a diff."""

import os

import pytest

from testsurfer import ExpectError, expect, match_snapshot


def test_screenshots_match_their_baselines(page, tmp_path, monkeypatch):
    monkeypatch.setenv("TESTSURFER_SNAPSHOT_DIR", str(tmp_path / "baselines"))
    monkeypatch.setenv("TESTSURFER_OUTPUT_DIR", str(tmp_path / "results"))
    monkeypatch.delenv("TESTSURFER_UPDATE_SNAPSHOTS", raising=False)

    page.set_content("<div id=box style='width:80px;height:40px;background:#08f'></div>")
    box = page.locator("#box")

    with pytest.raises(ExpectError) as first:
        expect(box).to_have_screenshot("box.png", timeout=2000)
    assert "no baseline; wrote" in str(first.value), str(first.value)
    expect(box).to_have_screenshot("box.png", timeout=2000)
    with pytest.raises(ExpectError):
        expect(page).to_have_screenshot("whole.png", timeout=2000)
    expect(page).to_have_screenshot("whole.png", timeout=2000)

    page.evaluate("document.getElementById('box').style.background = '#f80'")
    with pytest.raises(ExpectError) as changed:
        expect(box).to_have_screenshot("box.png", timeout=2000)
    assert "pixels differ" in str(changed.value), str(changed.value)
    assert os.path.exists(tmp_path / "results" / "box-actual.png")
    assert os.path.exists(tmp_path / "results" / "box-diff.png")

    # Bytes that are not images compare byte for byte.
    with pytest.raises(ExpectError):
        match_snapshot(b"hello", "greeting.txt")
    match_snapshot(b"hello", "greeting.txt")
    with pytest.raises(ExpectError):
        match_snapshot(b"bye", "greeting.txt")
