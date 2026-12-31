using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.VisualTree;
using NSubstitute;
using VelaShell.Controls;
using VelaShell.Core.Data;
using VelaShell.Core.Localization;
using VelaShell.Core.Models;
using VelaShell.Docking;
using VelaShell.Localization;
using VelaShell.Presentation.ViewModels;
using VelaShell.Terminal.Rendering;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

public sealed partial class WorkbenchTests
{
    [TestMethod]
    [DataRow(1.0, true)]
    [DataRow(1.25, false)]
    [DataRow(1.5, true)]
    [DataRow(2.0, false)]
    public Task CompactLayoutAlignsDocumentAndToolHeaders(double scale, bool light) => Session.RunOnUiAsync(() =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var model = new MainWindowViewModel(sftpService: FileService(),
            quickCommands: new QuickCommandsViewModel(Substitute.For<IQuickCommandRepository>()));
        var tree = model.Sidebar.SessionTree = new SessionTreeViewModel(Substitute.For<ISessionRepository>());
        tree.Nodes.Add(new(Guid.NewGuid(), "demo@lab", false));
        var terminal = new VelaTerminalControl { CursorBlink = false, FontSize = 14 };
        var tab = new TerminalTabViewModel(terminal) { Title = "demo@lab", ConnectionStatus = SessionStatus.Connected };
        terminal.Feed("demo@lab:~$ "u8.ToArray());
        model.Layout.AddDocument(new TerminalDocument(tab));
        model.GlobalCommandHistory.Record("ls -la", "demo@lab", null, "/home/demo", DateTimeOffset.Now);
        var window = new MainWindow { DataContext = model, Width = 1218, Height = 860,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Pump(window);
            var tools = window.Workbench!;
            tools.Show("files");
            tools.Show("history");
            Pump(window);
            var history = (CommandHistoryWindow)tools.View("history")!;
            var toolbar = history.FindControl<AdaptiveToolBar>("Toolbar")!;
            var strip = window.GetVisualDescendants().OfType<DockPanel>().Single(c => c.Name == "TabStripArea");
            var separator = window.GetVisualDescendants().OfType<Border>().Single(c => c.Name == "StripSeparator");
            var grip = window.GetVisualDescendants().OfType<Grid>().First(c => c.Name == "PART_Grip" && c.IsEffectivelyVisible);
            var plus = window.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "NewTabButton");
            double pixel = 1 / scale;
            foreach (int size in (int[])[12, 24, 9])
            {
                MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions { UiFontSize = size });
                tools.Show("history");
                Pump(window);
                Frame(window, $"compact-history-{scale}-{size}");
                var header = toolbar.FindAncestorOfType<Border>()!;
                double titleHeight = size == 24 ? 38 : 23;
                double fieldHeight = size == 24 ? 38 : 24;
                Assert.AreEqual(titleHeight, grip.Bounds.Height, pixel, "停靠标题");
                Assert.AreEqual(grip.Bounds.Height, strip.Bounds.Height, pixel, "会话与工具标题等高");
                Assert.AreEqual(1, separator.Bounds.Height, pixel);
                var plusTop = plus.TranslatePoint(default, strip)!.Value.Y;
                Assert.IsTrue(plusTop >= -pixel && plusTop + plus.Bounds.Height <= strip.Bounds.Height + pixel);
                Assert.AreEqual(strip.Bounds.Height / 2, plusTop + plus.Bounds.Height / 2, pixel, "新建按钮居中");
                Assert.AreEqual(fieldHeight + 5, header.Bounds.Height, 2 * pixel, "命令历史单行工具栏");
                Assert.AreEqual(fieldHeight, history.FindControl<TextBox>("SearchBox")!.Bounds.Height, pixel);
                Assert.AreEqual(fieldHeight, history.FindControl<ComboBox>("ScopeBox")!.Bounds.Height, pixel);
                AssertCentered(toolbar, pixel);

                tools.Show("transfers");
                Pump(window);
                Frame(window, $"compact-transfer-{scale}-{size}");
                var transfer = tools.View("transfers")!.GetVisualDescendants().OfType<AdaptiveToolBar>().Single();
                var transferHeader = transfer.FindAncestorOfType<Border>()!;
                Assert.AreEqual(fieldHeight, transferHeader.Bounds.Height, pixel, "传输操作栏");
                var clear = transfer.Children.OfType<Button>().Single(b => b.IsEffectivelyVisible);
                Assert.IsTrue(clear.Bounds.Height >= 20 - pixel);
                AssertCentered(transfer, pixel);
                Assert.AreEqual(14d, terminal.FontSize);
            }
        }
        finally
        {
            window.ForceClose();
            MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions());
        }
    });

    private static void AssertCentered(AdaptiveToolBar toolbar, double pixel)
    {
        foreach (var control in toolbar.Children.Where(c => c.IsEffectivelyVisible))
        {
            var bounds = control.Bounds;
            Assert.IsTrue(bounds.Height > 0 && bounds.Top >= -pixel && bounds.Bottom <= toolbar.Bounds.Height + pixel,
                $"{control.Name} {bounds} / {toolbar.Bounds}");
            Assert.AreEqual(toolbar.Bounds.Height / 2, bounds.Center.Y, pixel, control.Name);
            foreach (var text in control.GetVisualDescendants().OfType<TextBlock>().Where(c => c.IsEffectivelyVisible))
            {
                var y = text.TranslatePoint(default, control)!.Value.Y;
                Assert.IsTrue(y >= -pixel && y + text.Bounds.Height <= bounds.Height + pixel,
                    $"{text.Text} 在 {control.Name} 内被裁切");
            }
        }
    }
}
