// lab/tests/clock.spec.ts

using System.Threading.Tasks;
using NUnit.Framework;
using Testsurfer.Lab.Support;

namespace Testsurfer.Lab;

public class ClockTests : LabTest
{
    Task<string> IsoAsync() => Page.EvaluateAsync<string>("new Date().toISOString()");

    [Test]
    public async Task InstallFastForwardAndRunForDriveTimersAndDate()
    {
        await Page.Clock.InstallAsync(new() { Time = "2024-02-02T08:00:00Z" });
        await Page.GotoAsync("/page/timer5.html");
        Assert.That(await IsoAsync(), Does.StartWith("2024-02-02T08:00:0"));
        await Expect(Page.Locator("#o")).ToHaveTextAsync("wait");
        await Page.Clock.RunForAsync(5100);
        await Expect(Page.Locator("#o")).ToHaveTextAsync("ready");
        await Page.Clock.FastForwardAsync("01:00:00");
        Assert.That(await IsoAsync(), Does.StartWith("2024-02-02T09:00:"));
    }

    [Test]
    public async Task PauseAtHoldsTimeResumeLetsItRun()
    {
        await Page.GotoAsync("/page/timer.html");
        await Page.Clock.PauseAtAsync("2030-01-01T00:00:00Z");
        var a = await Page.EvaluateAsync<double>("Date.now()");
        await Page.WaitForTimeoutAsync(200);
        Assert.That(await Page.EvaluateAsync<double>("Date.now()"), Is.EqualTo(a));
        await Page.Clock.ResumeAsync();
        await Page.WaitForTimeoutAsync(200);
        Assert.That(await Page.EvaluateAsync<double>("Date.now()"), Is.GreaterThan(a));
    }

    [Test]
    public async Task SetFixedTimeAndSetSystemTime()
    {
        await Page.Clock.SetFixedTimeAsync("2020-05-05T00:00:00Z");
        await Page.GotoAsync("/page/timer.html");
        Assert.That(await IsoAsync(), Is.EqualTo("2020-05-05T00:00:00.000Z"));
        await Expect(Page.Locator("#o")).ToHaveTextAsync("ready");
    }
}
