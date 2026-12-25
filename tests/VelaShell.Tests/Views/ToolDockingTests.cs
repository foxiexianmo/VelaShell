using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using NSubstitute;
using VelaShell.Core.Data;
using VelaShell.Core.Localization;
using VelaShell.Core.Models;
using VelaShell.Docking;
using VelaShell.Docking.Controls;
using VelaShell.Localization;
using VelaShell.Presentation.Services;
using VelaShell.Presentation.ViewModels;
using VelaShell.Services;
using VelaShell.Terminal.Rendering;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class ToolDockingTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(ToolDockingTests).Assembly);

    private static void Pump(TopLevel root)
    {
        Dispatcher.UIThread.RunJobs();
        root.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Frame(TopLevel root, string name)
    {
        Pump(root);
        using var image = root.CaptureRenderedFrame();
        Assert.IsNotNull(image);
        if (Environment.GetEnvironmentVariable("VELA_DOCK_FRAMES") is { } folder)
            image.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static Point Center(Control c, TopLevel root) =>
        c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), root)!.Value;

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var p = Center(control, root);
        root.MouseMove(p);
        root.MouseDown(p, MouseButton.Left);
        root.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class Workbench : IDisposable
    {
        internal readonly Window Main;
        internal readonly ToolWorkspace Tools;
        internal readonly DockControl Host = new();
        internal readonly TextBox Terminal = new() { Text = "terminal" };
        internal Workbench()
        {
            ToolWorkspace.LocalizeDock();
            Main = new Window { Content = Host, Width = 1080, Height = 680, Position = new(75, 90) };
            Tools = new(Host, Terminal, null);
            foreach (var (id, title, side) in new[] { ("explorer","资源管理器",Alignment.Left), ("quick","快捷命令",Alignment.Left),
                         ("recent","最近连接",Alignment.Left), ("files","SFTP 文件管理器",Alignment.Bottom), ("words","文本着色器",Alignment.Right) })
                Tools.Register(id, () => title, () => new TextBox { Text = title }, side);
            Tools.Apply(ToolWorkspace.Default(true));
            Main.Show();
            Pump(Main);
        }
        internal Window Float(string id)
        {
            Tools.Factory.FloatDockable(Tools.Item(id)!);
            Pump(Main);
            var window = (Window)TopLevel.GetTopLevel(Tools.View(id)!)!;
            Assert.AreNotSame(Main, window);
            Pump(window);
            return window;
        }
        internal void Return(string id)
        {
            var floating = (Window)TopLevel.GetTopLevel(Tools.View(id)!)!;
            var button = floating.GetVisualDescendants().OfType<Button>().First(b => b.Name == "RestoreDockButton");
            Assert.IsFalse(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
            Click(button);
            Pump(Main);
            Assert.AreSame(Main, TopLevel.GetTopLevel(Tools.View(id)!));
            Assert.AreSame(Main, TopLevel.GetTopLevel(Terminal));
        }
        public void Dispose() { Tools.Dispose(); Main.Close(); }
    }

    [TestMethod]
    public Task ReturnAfterRestartKeepsOtherChangesAndOriginalOrder() => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        var tools = w.Tools;
        var origin = w.Main.Position;
        var view = tools.View("quick");
        w.Float("quick");
        tools.Show("words");
        tools.Factory.PinDockable(tools.Item("files")!);
        var json = JsonSerializer.Serialize(tools.Capture());
        tools.Apply(JsonSerializer.Deserialize<ToolLayout>(json)!);
        Pump(w.Main);
        w.Return("quick");
        var group = (IDock)tools.Item("recent")!.Owner!;
        CollectionAssert.AreEqual(new[] { "quick", "recent" }, group.VisibleDockables!.Select(t => t.Id).ToArray());
        Assert.AreSame(view, tools.View("quick"));
        Assert.AreSame(group.ActiveDockable, tools.Item("quick"));
        Assert.IsTrue(tools.Factory.IsDockablePinned(tools.Item("files")!, tools.Root));
        Assert.IsTrue(tools.IsOpen("words"));
        Assert.IsEmpty(tools.Capture().Windows);
        Assert.AreEqual(origin, w.Main.Position);
    });

    [TestMethod]
    public Task RestoreSplitGroupAndFallbackWithMissingPeers() => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        var tools = w.Tools;
        var explorer = (IDock)tools.Item("explorer")!.Owner!;
        var quick = (IDock)tools.Item("quick")!.Owner!;
        explorer.Proportion = .57;
        quick.Proportion = .43;
        w.Float("explorer");
        tools.Show("words");
        Pump(w.Main);
        w.Return("explorer");
        explorer = (IDock)tools.Item("explorer")!.Owner!;
        Assert.AreSame(explorer.Owner, quick.Owner);
        Assert.AreEqual(.57, explorer.Proportion, .02);
        tools.Show("recent");
        tools.Factory.FloatAllDockables(tools.Item("recent")!);
        Pump(w.Main);
        w.Return("recent");
        Assert.AreSame(tools.Item("quick")!.Owner, tools.Item("recent")!.Owner);
        Assert.AreSame(tools.Item("recent"), ((IDock)tools.Item("recent")!.Owner!).ActiveDockable);
        w.Float("quick");
        tools.Close("recent");
        tools.Close("explorer");
        w.Return("quick");
        Assert.IsTrue(tools.IsOpen("words"));
        Assert.IsEmpty(tools.Capture().Windows);
    });

    [TestMethod]
    public Task SessionDetailsStayOutOfFloatingReturnLocations() => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        const string id = "trace.internal-host.example";
        w.Tools.Register(id, () => id, () => new TextBox(), Alignment.Bottom, persistent: false);
        w.Tools.Show(id);
        Pump(w.Main);
        w.Float("files");
        w.Float(id);
        var snapshot = w.Tools.Capture();
        Assert.IsTrue(snapshot.Homes.ContainsKey("trace"));
        Assert.IsFalse(JsonSerializer.Serialize(snapshot).Contains("internal-host", StringComparison.Ordinal));
        w.Return(id);
        w.Return("files");
        Assert.AreSame(w.Tools.Item(id)!.Owner, w.Tools.Item("files")!.Owner);
    });

    [TestMethod]
    public Task DragFloatingGripBackIntoAnotherTool() => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        var origin = w.Main.Position;
        var floating = w.Float("explorer");
        floating.Position = new(1100, 100);
        var grip = floating.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "PART_Grip");
        Point start = Center(grip, floating);
        var target = w.Tools.View("files")!;
        var finish = floating.PointToClient(w.Main.PointToScreen(Center(target, w.Main)));
        floating.MouseMove(start);
        floating.MouseDown(start, MouseButton.Left);
        void Move(Point p)
        {
            floating.MouseMove(p, RawInputModifiers.LeftMouseButton);
            Pump(w.Main);
        }
        Move(start + new Vector(-18, 5));
        Move(finish);
        Move(finish + new Vector(1, 1));
        var guides = w.Main.GetVisualDescendants().OfType<ToolDockGuide>().ToList();
        Assert.IsTrue(guides.Any(g => g.Opacity > 0), $"Guides: {guides.Count}");
        var center = guides.Single(g => g.Name == "PART_CenterSelector");
        finish = floating.PointToClient(w.Main.PointToScreen(Center(center, w.Main)));
        Move(finish);
        Frame(w.Main, "floating-drag");
        floating.MouseUp(finish, MouseButton.Left);
        Pump(w.Main);
        Assert.AreSame(w.Main, TopLevel.GetTopLevel(w.Tools.View("explorer")!));
        Assert.AreSame(w.Tools.Item("files")!.Owner, w.Tools.Item("explorer")!.Owner);
        Assert.AreEqual(origin, w.Main.Position);
        Assert.IsEmpty(w.Tools.Capture().Windows);
    });

    [TestMethod]
    [DataRow(false, "Left")]
    [DataRow(false, "Top")]
    [DataRow(false, "Right")]
    [DataRow(false, "Bottom")]
    [DataRow(true, "Left")]
    [DataRow(true, "Top")]
    [DataRow(true, "Right")]
    [DataRow(true, "Bottom")]
    [DataRow(false, "Cancel")]
    public Task PointerDrop(bool global, string direction) => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        var main = w.Main;
        var explorer = w.Tools.View("explorer")!;
        var origin = main.Position;
        var old = w.Tools.Item("explorer")!.Owner;
        var start = Center(Grip(explorer), main);
        var target = w.Tools.View("files")!;
        var point = Center(target, main);
        BeginDrag(main, start, point);
        var guides = main.GetVisualDescendants().OfType<ToolDockGuide>().Where(g => g.Opacity > 0 &&
            (g.GetVisualAncestors().OfType<GlobalDockTarget>().Any() == global)).ToList();
        Assert.AreEqual(global ? 4 : 5, guides.Count);
        if (direction == "Cancel")
        {
            main.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            main.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            main.MouseUp(point, MouseButton.Left);
            Pump(main);
            Assert.AreSame(old, w.Tools.Item("explorer")!.Owner);
            Assert.IsEmpty(w.Tools.Capture().Windows);
        }
        else
        {
            var guide = guides.Single(g => g.Name == $"PART_{direction}Selector");
            point = Center(guide, main);
            main.MouseMove(point, RawInputModifiers.LeftMouseButton);
            Pump(main);
            Assert.IsGreaterThan(0d, guide.PreviewOpacity);
            main.MouseUp(point, MouseButton.Left);
            Pump(main);
            Assert.AreSame(main, TopLevel.GetTopLevel(explorer));
            var p = Center(explorer, main);
            var relative = Center(global ? w.Terminal : target, main);
            Assert.IsTrue(direction switch
            {
                "Left" => p.X < relative.X, "Right" => p.X > relative.X,
                "Top" => p.Y < relative.Y, _ => p.Y > relative.Y
            }, $"{direction} {p} {relative}");
        }
        Assert.AreEqual(origin, main.Position);
        Assert.IsFalse(main.GetVisualDescendants().OfType<ToolDockGuide>().Any(g => g.Opacity > 0));
    });

    private static Grid Grip(Control view) => view.GetVisualAncestors().OfType<ToolChromeControl>().First()
        .GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "PART_Grip");

    private static void BeginDrag(Window main, Point start, Point point)
    {
        main.MouseMove(start);
        main.MouseDown(start, MouseButton.Left);
        main.MouseMove(start + new Vector(18, 4), RawInputModifiers.LeftMouseButton);
        Pump(main);
        main.MouseMove(point, RawInputModifiers.LeftMouseButton);
        Pump(main);
        main.MouseMove(point + new Vector(1, 0), RawInputModifiers.LeftMouseButton);
        Pump(main);
    }

    [TestMethod]
    public Task MenuAndAllThemeFrames() => Session.RunOnUiAsync(() =>
    {
        var app = Application.Current!;
        var variant = app.RequestedThemeVariant;
        var dark = app.Resources.ThemeDictionaries[ThemeVariant.Dark];
        var light = app.Resources.ThemeDictionaries[ThemeVariant.Light];
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var profiles = Substitute.For<ISessionRepository>();
        profiles.GetAllSessionsAsync().Returns(new List<SessionProfile> { new() { Name = "build-linux" } });
        var model = new MainWindowViewModel(sessionRepository: profiles,
            quickCommands: new QuickCommandsViewModel(Substitute.For<IQuickCommandRepository>()));
        model.Sidebar.SessionTree = new SessionTreeViewModel(profiles);
        model.Sidebar.SessionTree.Nodes.Add(new(Guid.NewGuid(), "Production", true) { IsExpanded = true });
        var terminal = new VelaTerminalControl { CursorBlink = false };
        model.Layout.AddDocument(new TerminalDocument(new TerminalTabViewModel(terminal)
            { Title = "build-linux", ConnectionStatus = SessionStatus.Connected }));
        var main = new MainWindow { Width = 1160, Height = 720, DataContext = model };
        try
        {
            main.Show();
            main.Position = new(80, 110);
            Pump(main);
            var menu = main.GetVisualDescendants().OfType<Menu>().Single().Items.OfType<MenuItem>()
                .Single(i => Equals(i.Header, "工具"));
            var sidebar = main.GetVisualDescendants().OfType<SidebarView>().Single();
            foreach (var state in new[] { WindowState.Normal, WindowState.Maximized, WindowState.Normal })
            {
                main.WindowState = state;
                Pump(main);
                var bounds = (main.Position, main.ClientSize, main.WindowState);
                var width = sidebar.Bounds.Width;
                foreach (bool expected in new[] { true, false })
                {
                    Click(menu);
                    Pump(main);
                    var words = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "文本着色器"));
                    Click(words);
                    Pump(main);
                    Assert.AreEqual(expected, main.GetVisualDescendants().OfType<WordColorsView>().Any());
                    Assert.AreEqual(bounds, (main.Position, main.ClientSize, main.WindowState));
                    Assert.AreEqual(width, sidebar.Bounds.Width, 2, $"sidebar after toggle {expected}");
                }
            }
            model.Commands.Execute("tools.words");
            Pump(main);
            var control = main.GetVisualDescendants().OfType<DockControl>().First();
            var factory = control.Layout!.Factory!;
            var wordsView = main.GetVisualDescendants().OfType<WordColorsView>().Single();
            var quick = main.GetVisualDescendants().OfType<QuickCommandsView>().Single();
            var explorer = main.GetVisualDescendants().OfType<SidebarView>().Single();
            var tool = ((IDock)Grip(explorer).DataContext!).ActiveDockable!;
            int gripOffset = 8;
            terminal.Feed("user@build-linux:~$ ls -l\r\nproject  bin  src\r\nuser@build-linux:~$ "u8.ToArray());
            foreach (var theme in UiThemeCatalog.All)
            {
                ThemeTokenApplier.Apply(app, theme);
                app.RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
                double scale = theme.Id switch { "nord" => 1.25, "sakura" => 1.5, "one-dark" => 2, _ => 1 };
                main.SetRenderScaling(scale);
                TerminalSettingsApplier.Apply(terminal, new AppSettings(), theme);
                Frame(main, theme.Id + "-before");
                // 连续主题在同一标题栏独立起拖，错开按下点以免快速执行时被识别为双击浮动。
                var start = Center(Grip(explorer), main) + new Vector(gripOffset, 0);
                gripOffset = -gripOffset;
                BeginDrag(main, start, Center(wordsView, main));
                var guides = main.GetVisualDescendants().OfType<ToolDockGuide>().Where(g => g.Opacity > 0).ToArray();
                Assert.AreEqual(9, guides.Length, theme.Id);
                foreach (var guide in guides)
                {
                    var box = new Rect(Center(guide, main) - new Vector(guide.Bounds.Width / 2, guide.Bounds.Height / 2), guide.Bounds.Size);
                    Assert.IsFalse(guides.Any(g => g != guide && box.Contains(Center(g, main))), $"{theme.Id} {guide.Name}");
                }
                var target = guides.Single(g => g.Name == "PART_LeftSelector" && g.TemplatedParent is DockTarget);
                var left = Center(target, main);
                main.MouseMove(left, RawInputModifiers.LeftMouseButton);
                Pump(main);
                Assert.IsGreaterThan(0d, target.PreviewOpacity);
                Frame(main, theme.Id + "-drag");
                main.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                main.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                main.MouseUp(left, MouseButton.Left);
                Pump(main);
                factory.FloatDockable(tool);
                Pump(main);
                var fl = (Window)TopLevel.GetTopLevel(explorer)!;
                fl.SetRenderScaling(scale);
                Frame(fl, theme.Id + "-float");
                var restore = fl.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RestoreDockButton");
                Assert.AreEqual("恢复到原停靠位置", ToolTip.GetTip(restore));
                Click(restore);
                Pump(main);
                Assert.AreSame(main, TopLevel.GetTopLevel(explorer));
                Assert.AreSame(main, TopLevel.GetTopLevel(terminal));
                Frame(main, theme.Id + "-after");
                factory.PinDockable(tool);
                Frame(main, theme.Id + "-rail");
                var rail = main.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PinnedRail" && b.IsEffectivelyVisible);
                Assert.IsNotNull(rail.BorderBrush);
                Assert.AreEqual(new Thickness(1), rail.BorderThickness);
                var strip = quick.GetVisualAncestors().OfType<ToolControl>().First().GetVisualDescendants().OfType<ToolTabStrip>().Single();
                Assert.AreEqual(1d, strip.BorderThickness.Bottom);
                factory.PinDockable(tool);
                Pump(main);
            }
        }
        finally
        {
            main.ForceClose();
            app.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;
            app.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
            app.RequestedThemeVariant = variant;
        }
    });
}
