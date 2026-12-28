using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NSubstitute;
using VelaShell.Controls;
using VelaShell.Core.Data;
using VelaShell.Docking;
using VelaShell.Presentation.ViewModels;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class ToolPaneScrollTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(ToolPaneScrollTests).Assembly);

    [TestMethod]
    [DataRow("explorer")]
    [DataRow("quick")]
    [DataRow("recent")]
    [DataRow("files")]
    [DataRow("words")]
    [DataRow("notifications")]
    [DataRow("tunnel")]
    [DataRow("xserver")]
    [DataRow("transfers")]
    [DataRow("palette")]
    [DataRow("channels")]
    [DataRow("history")]
    [DataRow("plugins")]
    [DataRow("processes.session")]
    [DataRow("monitor.session")]
    [DataRow("trace.host")]
    [DataRow("search")]
    public Task ToolContentScrollsOnlyOnOverflow(string id) => Session.RunOnUiAsync(() =>
    {
        Control view = id switch
        {
            "explorer" => new SidebarView(),
            "quick" => new QuickCommandsView
            {
                DataContext = new QuickCommandRunnerViewModel(new QuickCommandsViewModel(Substitute.For<IQuickCommandRepository>()))
            },
            "recent" => new RecentConnectionsView(),
            "files" => Files(),
            "words" => new WordColorsView(new MainWindowViewModel().CreateWordColors()),
            "notifications" => new NotificationPanelView(),
            "tunnel" => new TunnelPanelView(),
            "xserver" => new XServerPanelView(),
            "transfers" => new FileTransferView(),
            "palette" => new CommandPaletteView(),
            "channels" => new ChannelManagerWindow { DataContext = new ChannelManagerViewModel(new MainWindowViewModel()) },
            "history" => new CommandHistoryWindow(),
            "plugins" => new PluginManagerWindow(),
            "processes.session" => new ProcessManagerView(),
            "monitor.session" => new ResourceMonitorWindow(),
            "trace.host" => new TraceRouteWindow(),
            "search" => Search(),
            _ => throw new ArgumentOutOfRangeException(nameof(id))
        };
        var scroll = new ToolPaneScrollViewer(id, view);
        var window = new Window { Width = 1200, Height = 720, Content = scroll };
        try
        {
            window.Show();
            Resize(1200, 720);
            CheckAxes(false, false);
            Resize(72, 720);
            CheckAxes(true, false);
            Resize(1200, 12);
            CheckAxes(false, true);
            Resize(72, 12);
            CheckAxes(true, true);
            scroll.Offset = default;
            Resize(320, 190);
            CheckCaptions();
            foreach (var toolbar in view.GetVisualDescendants().OfType<AdaptiveToolBar>().Where(c => c.IsEffectivelyVisible))
            {
                foreach (var item in toolbar.Children.Where(c => c.IsVisible && c is not Popup))
                {
                    Assert.IsTrue(item.Bounds.Left >= -1 && item.Bounds.Right <= toolbar.Bounds.Width + 1,
                        $"{id} / {item.Name} / {item.Bounds} / {toolbar.Bounds}");
                    Assert.IsTrue(item.Bounds.Top >= -1 && item.Bounds.Bottom <= toolbar.Bounds.Height + 1,
                        $"{id} / {item.Name} / {item.Bounds} / {toolbar.Bounds}");
                }
            }
            if (Environment.GetEnvironmentVariable("VELA_TOOL_FRAMES") is { } folder)
            {
                using var frame = window.CaptureRenderedFrame();
                Assert.IsNotNull(frame);
                frame.Save(Path.Combine(folder, id + ".png"), PngBitmapEncoderOptions.Default);
            }
            Resize(1200, 720);
            CheckAxes(false, false);
            CheckCaptions();
            Assert.AreEqual(default(Vector), scroll.Offset);
            Assert.AreSame(window, TopLevel.GetTopLevel(view));
        }
        finally
        {
            window.Close();
            (view.DataContext as IDisposable)?.Dispose();
        }

        void Resize(int width, int height)
        {
            window.Width = width;
            window.Height = height;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        void CheckCaptions()
        {
            foreach (var label in view.GetVisualDescendants().OfType<TextBlock>()
                         .Where(t => t.Classes.Contains("tool-caption") || t.Classes.Contains("action-label")))
            {
                var button = label.FindAncestorOfType<Button>()!;
                if (!button.IsEffectivelyVisible) continue;
                if (window.ClientSize.Width >= 1200) Assert.IsTrue(label.IsEffectivelyVisible, id);
                if (!label.IsEffectivelyVisible) continue;
                var x = label.TranslatePoint(default, button)!.Value.X;
                Assert.IsTrue(x >= -1 && x + label.Bounds.Width <= button.Bounds.Width + 1,
                    $"{id} / {window.ClientSize} / {label.Text} / {x} / {label.Bounds} / {button.Bounds}");
            }
        }

        void CheckAxes(bool x, bool y)
        {
            var viewers = scroll.GetSelfAndVisualDescendants().OfType<ScrollViewer>()
                .Where(s => s.IsEffectivelyVisible && s.Viewport.Width > 0 && s.Viewport.Height > 0).ToArray();
            string message = $"{id}, {window.ClientSize} / {scroll.Extent} / {scroll.Viewport}";
            Assert.AreEqual(x, scroll.Extent.Width > scroll.Viewport.Width + 0.5, message);
            if (id is "tunnel" or "xserver" or "transfers")
            {
                if (y) Assert.IsTrue(viewers.Any(s => s.Extent.Height > s.Viewport.Height), message);
            }
            else Assert.AreEqual(y, scroll.Extent.Height > scroll.Viewport.Height + 0.5, message);
            foreach (var bar in scroll.GetVisualDescendants().OfType<ScrollBar>()
                         .Where(b => b.TemplatedParent == scroll))
                Assert.AreEqual(bar.Orientation == Orientation.Horizontal ? x : scroll.Extent.Height > scroll.Viewport.Height,
                    bar.IsEffectivelyVisible, message);
            scroll.Offset = new Vector(100, 100);
            if (x) Assert.IsGreaterThan(0d, scroll.Offset.X, message);
            if (y && scroll.Extent.Height > scroll.Viewport.Height) Assert.IsGreaterThan(0d, scroll.Offset.Y, message);
        }

        static Control Files()
        {
            var files = new FileBrowserView { DataContext = new FileBrowserViewModel(null, Guid.NewGuid()) { IsVisible = true } };
            files.EnableToolScrolling();
            return files;
        }

        static Control Search()
        {
            var bar = new TerminalTabView().FindControl<Border>("SearchBar")!;
            ((Panel)bar.Parent!).Children.Remove(bar);
            bar.IsVisible = true;
            return bar;
        }
    });

    [TestMethod]
    public Task ReflowKeepsFocusAndDoesNotInterfereWithWheelOrDragging() => Session.RunOnUiAsync(() =>
    {
        var text = new TextBox { Text = "server" };
        AdaptiveToolBar.SetFlex(text, 90);
        var button = new Button { Width = 160 };
        var bar = new AdaptiveToolBar { ItemSpacing = 6, Children = { text, button } };
        var scroll = new ToolPaneScrollViewer("search", bar);
        var window = new Window { Content = scroll, Width = 440, Height = 120 };
        try
        {
            window.Show();
            text.Focus();
            foreach (int width in new[] { 440, 260, 205, 440 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.AreEqual(width < 256, button.Bounds.Y >= text.Bounds.Bottom);
                Assert.AreEqual("server", text.Text);
                Assert.IsTrue(text.IsFocused);
                Assert.AreEqual(0d, scroll.Offset.X);
            }
            window.Width = 128;
            window.Height = 42;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.MouseWheel(new Point(8, 38), new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();
            Assert.IsGreaterThan(0d, scroll.Offset.Y);
            var horizontal = scroll.GetVisualDescendants().OfType<ScrollBar>()
                .Single(b => b.TemplatedParent == scroll && b.Orientation == Orientation.Horizontal);
            var thumb = horizontal.GetVisualDescendants().OfType<Thumb>().Single();
            // 未展开时水平滑块画在底部 2px。按真正绘制的滑块，避免按到透明轨道。
            var p = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height - 1), window)!.Value;
            bool pressed = false;
            thumb.AddHandler(InputElement.PointerPressedEvent, (_, _) => pressed = true,
                Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            window.MouseMove(p);
            Dispatcher.UIThread.RunJobs();
            window.MouseDown(p, MouseButton.Left);
            for (int i = 1; i <= 4; i++)
            {
                window.MouseMove(p.WithX(p.X + 6 * i), RawInputModifiers.LeftMouseButton);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            window.MouseUp(p.WithX(p.X + 24), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.IsTrue(pressed, $"{p}, {thumb.Bounds}, {horizontal.Bounds}, {window.InputHitTest(p)}");
            Assert.IsGreaterThan(0d, scroll.Offset.X, $"{horizontal.Value} / {horizontal.Maximum}");
        }
        finally { window.Close(); }
    });
}
