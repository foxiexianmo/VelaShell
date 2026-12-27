using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelaShell.Core.Models;
using VelaShell.Views;
using VelaShell.Behaviors;
using VelaShell.PluginSdk.Rpc;
using VelaShell.Services.Plugins;
using VelaShell.Tests.TestSupport;

namespace VelaShell.Tests.Views;

[TestClass]
[TestCategory("Plugins")]
public sealed class PluginThemeTokensTests
{
    private static HeadlessUnitTestSession _session = null!;

    [ClassInitialize]
    public static void Init(TestContext _) =>
        _session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(PluginThemeTokensTests).Assembly);

    [TestMethod]
    public Task ButtonOrder_IsIncludedInIsolatedPluginResources() => _session.RunOnUiAsync(async () =>
    {
        var resources = Application.Current!.Resources;
        const string key = DialogButtonOrder.ResourceKey;
        bool present = resources.TryGetValue(key, out object? previous);
        try
        {
            foreach (bool mac in new[] { true, false })
            {
                resources[key] = mac;
                var tokens = await PluginThemeTokens.CollectAsync();
                ThemeTokenDto token = tokens.Single(t => t.Key == key);
                Assert.AreEqual("bool", token.Kind);
                Assert.AreEqual(mac, bool.Parse(token.Value));
            }
        }
        finally
        {
            if (present) resources[key] = previous;
            else resources.Remove(key);
        }
    });

    [TestMethod]
    public Task IsolatedWindowTitleSubtitleAndContentTrackUiSize() => _session.RunOnUiAsync(async () =>
    {
        // 用实际 PluginHost 窗口验证快照里的字号，避免为测试公开隔离进程内部的窗口类型。
        var shell = Type.GetType("VelaShell.PluginHost.PluginHostShellWindow, VelaShell.PluginHost", true)!;
        var window = (Window)Activator.CreateInstance(shell, "Title", "Subtitle",
            new TextBlock { Text = "Body" }, null, null)!;
        var app = Application.Current!;
        try
        {
            window.Width = 640;
            window.Height = 360;
            window.Show();
            foreach (int size in (int[])[12, 24, 9, 14])
            {
                MainWindow.ApplyUiFontTokens(app, new AppearanceOptions { UiFontSize = size });
                var snapshot = await PluginThemeTokens.CollectAsync();
                var keys = snapshot.ToDictionary(t => t.Key, t => t.Value);
                foreach (string key in (string[])["VelaUiFontSize", "VelaFontSize10", "VelaFontSizeDesc"])
                {
                    Assert.AreEqual(size.ToString(System.Globalization.CultureInfo.InvariantCulture), keys[key]);
                }
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                UiFontSettingsTests.AssertUniformText(window, size);
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Contains("Title", texts);
                Assert.Contains("Subtitle", texts);
                Assert.Contains("Body", texts);
            }
        }
        finally
        {
            window.Close();
            MainWindow.ApplyUiFontTokens(app, new AppearanceOptions());
        }
    });

    [TestMethod]
    public void Collect_ResolvesBrushDoubleAndFontTokens()
    {
        _session.Dispatch(async () =>
        {
            IReadOnlyList<ThemeTokenDto> tokens = await PluginThemeTokens.CollectAsync();
            var byKey = tokens.ToDictionary(t => t.Key);

            // 语义画刷(主题字典,当前变体解析):#AARRGGBB。
            ThemeTokenDto error = byKey["VelaError"];
            Assert.AreEqual("brush", error.Kind);
            Assert.StartsWith("#", error.Value);

            // 旧版字号兼容键(与主题无关的 double)。
            ThemeTokenDto fontSize = byKey["VelaFontSize12"];
            Assert.AreEqual("double", fontSize.Kind);
            Assert.AreEqual(12d, double.Parse(fontSize.Value, System.Globalization.CultureInfo.InvariantCulture));

            // 字体令牌:内嵌集合段(fonts:...#)被剔除,只留可移植回退链。
            ThemeTokenDto uiFont = byKey["VelaUiFont"];
            Assert.AreEqual("font", uiFont.Kind);
            Assert.IsFalse(uiFont.Value.Contains('#'), $"内嵌字体段应被剔除: {uiFont.Value}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(uiFont.Value));

            // 图标几何等非 Vela* 或不可序列化资源不外发。
            Assert.DoesNotContain(k => k.StartsWith("Icon.", StringComparison.Ordinal), byKey.Keys);
            return true;
        }, CancellationToken.None).GetAwaiter().GetResult();
    }
}
