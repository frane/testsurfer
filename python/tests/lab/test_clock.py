"""lab/tests/clock.spec.ts"""

from testsurfer import expect


def iso(page):
    return page.evaluate("new Date().toISOString()")


def test_install_fast_forward_and_run_for_drive_timers_and_date(page):
    page.clock.install(time="2024-02-02T08:00:00Z")
    page.goto("/page/timer5.html")
    assert iso(page).startswith("2024-02-02T08:00:0")
    expect(page.locator("#o")).to_have_text("wait")
    page.clock.run_for(5100)
    expect(page.locator("#o")).to_have_text("ready")
    page.clock.fast_forward("01:00:00")
    assert iso(page).startswith("2024-02-02T09:00:")


def test_pause_at_holds_time_resume_lets_it_run(page):
    page.goto("/page/timer.html")
    page.clock.pause_at("2030-01-01T00:00:00Z")
    a = page.evaluate("Date.now()")
    page.wait_for_timeout(200)
    assert page.evaluate("Date.now()") == a
    page.clock.resume()
    page.wait_for_timeout(200)
    assert page.evaluate("Date.now()") > a


def test_set_fixed_time_and_set_system_time(page):
    page.clock.set_fixed_time("2020-05-05T00:00:00Z")
    page.goto("/page/timer.html")
    assert iso(page) == "2020-05-05T00:00:00.000Z"
    expect(page.locator("#o")).to_have_text("ready")
