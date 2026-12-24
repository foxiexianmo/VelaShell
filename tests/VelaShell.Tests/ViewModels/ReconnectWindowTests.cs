using VelaShell.Core.Models;
using VelaShell.Services;

namespace VelaShell.Tests.ViewModels;

[TestClass]
[TestCategory("Reconnect")]
public sealed class ReconnectWindowTests
{
    [TestMethod]
    public void DefaultWindowIncludesSixtyAttemptsInTwoMinutes()
    {
        var options = new GeneralOptions();
        var window = new ReconnectWindow(123, options.ReconnectIntervalSeconds, options.MaxRetries);
        Assert.AreEqual(60, window.Limit);
        Assert.AreEqual(120000L, window.Remaining(123));
        long now = 123;
        for (int n = 0; n < 60; n++)
        {
            long? delay = window.Delay(now, n);
            Assert.IsNotNull(delay);
            now += delay.Value;
            Assert.AreEqual(123L + n * 2000, now);
            now += 127; // 模拟每次握手耗时，不能累加到重试周期上。
        }
        Assert.IsNull(window.Delay(now, 60));
        Assert.AreEqual(0L, window.Remaining(120123));
        Assert.IsNull(window.Delay(120123, 1));
    }

    [TestMethod]
    public void LongAttemptSkipsMissedTicksAndCannotExtendDeadline()
    {
        var window = new ReconnectWindow(0, 2, 60);
        Assert.AreEqual(1500L, window.Delay(30500, 1));
        Assert.AreEqual(89500L, window.Remaining(30500));
        Assert.IsNull(window.Delay(118001, 5));
        Assert.IsNull(window.Delay(300000, 5));
        Assert.AreEqual(0L, window.Remaining(300000));
    }

    [TestMethod]
    public void LegacyDefaultsMigrateOnlyOnceAndCustomValuesSurvive()
    {
        var settings = new AppSettings();
        GeneralOptions options = settings.General;
        options.MaxRetries = 3;
        options.ReconnectIntervalSeconds = 5;
        settings.Normalize();
        Assert.AreEqual(60, options.MaxRetries);
        Assert.AreEqual(2, options.ReconnectIntervalSeconds);
        options.MaxRetries = 3;
        options.ReconnectIntervalSeconds = 5;
        settings.Normalize();
        Assert.AreEqual(3, options.MaxRetries);
        Assert.AreEqual(5, options.ReconnectIntervalSeconds);
        var custom = new AppSettings();
        custom.General.MaxRetries = 8;
        custom.General.ReconnectIntervalSeconds = 7;
        custom.Normalize();
        Assert.AreEqual(8, custom.General.MaxRetries);
        Assert.AreEqual(7, custom.General.ReconnectIntervalSeconds);
    }
}
