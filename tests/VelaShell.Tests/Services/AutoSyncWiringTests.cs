using Avalonia.Headless;
using NSubstitute;
using VelaShell.Core.Data;
using VelaShell.Core.Models;
using VelaShell.Core.Sync;
using VelaShell.Tests.TestSupport;

namespace VelaShell.Tests.Services;

/// <summary>
/// 自动同步的接线(<see cref="App.WireAutoSync" />):哪些本机改动给主载荷打「本机改过」、哪些只排一次同步。
/// </summary>
/// <remarks>
/// 布局模板不在主载荷里(按 Id 逐条合并)。存一个模板若也给主载荷打上标记,双端都改的那一轮按时间比,
/// 刚存过模板的这台就成了「较新」,把自己旧的设置与连接整份推上去、盖掉别的设备刚改的。
/// </remarks>
[TestClass]
[TestCategory("Sync")]
public sealed class AutoSyncWiringTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(AutoSyncWiringTests).Assembly);

    /// <summary>同步服务替身:每读一次同步配置就放行一次 <paramref name="reads" />,每同步一次放行一次 <paramref name="syncs" />。</summary>
    private static IGistSyncService Sync(SyncSettings config, SemaphoreSlim reads, SemaphoreSlim? syncs = null)
    {
        IGistSyncService sync = Substitute.For<IGistSyncService>();
        sync.GetSyncSettingsAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            reads.Release();
            return Task.FromResult(config);
        });
        sync.SyncNowAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            syncs?.Release();
            return Task.FromResult(new SyncResult(SyncAction.UpToDate, true, "ok"));
        });
        return sync;
    }

    private static async Task WaitAsync(SemaphoreSlim signal, string what) =>
        Assert.IsTrue(await signal.WaitAsync(Timeout), $"等不到{what}");

    [TestMethod]
    public Task ASettingsSave_StillMarksTheMainPayloadAsChanged() => Session.RunOnUiAsync(async () =>
    {
        var reads = new SemaphoreSlim(0);
        IGistSyncService sync = Sync(new SyncSettings(), reads);
        ISettingsService settings = Substitute.For<ISettingsService>();
        new App().WireAutoSync(sync, settings, null);
        await WaitAsync(reads, "启动那次读配置");

        settings.SettingsSaved += Raise.Event<Action<AppSettings>>(new AppSettings());
        await WaitAsync(reads, "设置保存排的那次同步");

        await sync.Received(1).MarkLocalChangedAsync(Arg.Any<CancellationToken>());
    });

}
