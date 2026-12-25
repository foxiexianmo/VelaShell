using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    [DataRow("Center", false)]
    [DataRow("Left", false)]
    [DataRow("Top", false)]
    [DataRow("Right", false)]
    [DataRow("Bottom", false)]
    [DataRow("Left", true)]
    [DataRow("Top", true)]
    [DataRow("Right", true)]
    [DataRow("Bottom", true)]
    public Task DragFloatingGripBackIntoAnotherTool(string direction, bool global) => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        var origin = w.Main.Position;
        var floating = w.Float("explorer");
        floating.Position = new(1100, 100);
        var grip = floating.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "PART_Grip");
        Point start = Center(grip, floating);
        var target = w.Tools.View("files")!;
        var finish = w.Main.PointToScreen(Center(target, w.Main));
        var down = floating.PointToScreen(start);
        floating.MouseMove(start);
        floating.MouseDown(start, MouseButton.Left);
        void Move(PixelPoint p)
        {
            floating.MouseMove(floating.PointToClient(p), RawInputModifiers.LeftMouseButton);
            Pump(w.Main);
        }
        Move(down + new PixelPoint(-18, 5));
        Move(finish);
        Move(finish + new PixelPoint(1, 1));
        var guides = w.Main.GetVisualDescendants().OfType<ToolDockGuide>().ToList();
        Assert.IsTrue(guides.Any(g => g.Opacity > 0), $"Guides: {guides.Count}");
        var guide = guides.Single(g => g.Name == $"PART_{direction}Selector" &&
            g.GetVisualAncestors().OfType<GlobalDockTarget>().Any() == global);
        finish = w.Main.PointToScreen(Center(guide, w.Main));
        Move(finish);
        Assert.IsGreaterThan(0d, guide.PreviewOpacity);
        Frame(w.Main, $"floating-drag-{direction}-{global}");
        floating.MouseUp(floating.PointToClient(finish), MouseButton.Left);
        Pump(w.Main);
        var explorer = w.Tools.View("explorer")!;
        Assert.AreSame(w.Main, TopLevel.GetTopLevel(explorer));
        if (direction == "Center")
            Assert.AreSame(w.Tools.Item("files")!.Owner, w.Tools.Item("explorer")!.Owner);
        else
        {
            var p = Center(explorer, w.Main);
            var relative = Center(global ? w.Terminal : target, w.Main);
            Assert.IsTrue(direction switch
            {
                "Left" => p.X < relative.X, "Right" => p.X > relative.X,
                "Top" => p.Y < relative.Y, _ => p.Y > relative.Y
            }, $"{direction} {p} {relative}");
        }
        Assert.AreEqual(origin, w.Main.Position);
        Assert.IsEmpty(w.Tools.Capture().Windows);
    });

    [TestMethod]
    [DataRow(1d, false)]
    [DataRow(1.25, false)]
    [DataRow(1.5, false)]
    [DataRow(1.5, true)]
    public Task FloatingHeaderTracksPointerBeforeRelease(double scale, bool cancel) => Session.RunOnUiAsync(() =>
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows floating window movement");
        using var w = new Workbench();
        var mainBounds = (w.Main.Position, w.Main.ClientSize);
        var floating = w.Float("explorer");
        floating.SetRenderScaling(scale);
        floating.Position = new(123, 135);
        Pump(floating);
        var frame = w.Tools.Root.Windows!.Single();
        var original = floating.Position;
        var hint = floating.TransparencyLevelHint;
        var grip = Grip(w.Tools.View("explorer")!);
        var point = Center(grip, floating);
        var down = floating.PointToScreen(point);
        floating.MouseMove(point);
        floating.MouseDown(point, MouseButton.Left);
        void Move(int dx, int dy)
        {
            var delta = new PixelPoint(dx, dy);
            floating.MouseMove(floating.PointToClient(down + delta), RawInputModifiers.LeftMouseButton);
            Pump(w.Main);
            Assert.AreEqual(original + delta, floating.Position);
            Assert.AreSame(frame, w.Tools.Root.Windows!.Single());
        }
        Move(30, 15);
        Move(120, 105);
        Assert.IsTrue(w.Main.GetVisualDescendants().OfType<ToolDockGuide>().Any(g => g.Opacity > 0));
        Assert.IsLessThan(1d, floating.Opacity);
        if (!cancel)
        {
            Move(1260, 60);
            Assert.IsFalse(w.Main.GetVisualDescendants().OfType<ToolDockGuide>().Any(g => g.Opacity > 0));
        }
        if (cancel)
        {
            floating.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            floating.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        }
        floating.MouseUp(point, MouseButton.Left);
        Pump(w.Main);
        var expected = cancel ? original : original + new PixelPoint(1260, 60);
        Assert.AreEqual(expected, floating.Position);
        Assert.AreEqual(1d, floating.Opacity);
        Assert.AreSame(hint, floating.TransparencyLevelHint);
        Assert.IsFalse(w.Main.GetVisualDescendants().OfType<ToolDockGuide>().Any(g => g.Opacity > 0));
        Assert.AreSame(frame, w.Tools.Root.Windows!.Single());
        Assert.AreSame(floating, TopLevel.GetTopLevel(w.Tools.View("explorer")!));
        var saved = w.Tools.Capture().Windows.Single();
        Assert.AreEqual((double)expected.X, saved.X, 1);
        Assert.AreEqual((double)expected.Y, saved.Y, 1);
        Assert.AreEqual(mainBounds, (w.Main.Position, w.Main.ClientSize));
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task FloatingGroupOverWorkspaceKeepsHostAndClearsGuides(bool captureLost) => Session.RunOnUiAsync(() =>
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows floating window movement");
        using var w = new Workbench();
        var group = w.Tools.Item("quick")!.Owner;
        w.Tools.Factory.FloatDockable(group!);
        Pump(w.Main);
        var frame = w.Tools.Root.Windows!.Single();
        var floating = (Window)frame.Host!;
        floating.Position = new(160, 118);
        Pump(floating);
        var origin = floating.Position;
        var start = Center(Grip(w.Tools.View("quick")!), floating);
        var down = floating.PointToScreen(start);
        IPointer? pointer = null;
        floating.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
        floating.MouseMove(start);
        floating.MouseDown(start, MouseButton.Left);
        floating.MouseMove(start + new Vector(24, 12), RawInputModifiers.LeftMouseButton);
        Pump(w.Main);
        var screen = w.Main.PointToScreen(new Point(500, 172));
        floating.MouseMove(floating.PointToClient(screen), RawInputModifiers.LeftMouseButton);
        Pump(w.Main);
        Assert.AreEqual(origin + (screen - down), floating.Position);
        var guides = w.Main.GetVisualDescendants().OfType<ToolDockGuide>().Where(g => g.Opacity > 0).ToArray();
        Assert.IsNotEmpty(guides);
        Assert.IsTrue(guides.All(g => g.PreviewOpacity == 0));
        if (captureLost) pointer!.Capture(null);
        floating.MouseUp(floating.PointToClient(screen), MouseButton.Left);
        Pump(w.Main);
        Assert.AreEqual(captureLost ? origin : origin + (screen - down), floating.Position);
        Assert.AreSame(frame, w.Tools.Root.Windows!.Single());
        Assert.AreSame(group, w.Tools.Item("quick")!.Owner);
        Assert.AreSame(group, w.Tools.Item("recent")!.Owner);
        Assert.IsFalse(w.Main.GetVisualDescendants().OfType<ToolDockGuide>().Any(g => g.Opacity > 0));
        Assert.AreEqual(1d, floating.Opacity);
    });

    [TestMethod]
    public Task HeaderMovesWholeGroupAndBottomTabCanLeaveFloatingGroup() => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        var quick = w.Tools.Item("quick")!;
        var recent = w.Tools.Item("recent")!;
        var end = new Point(1220, 270);
        BeginDrag(w.Main, Center(Grip(w.Tools.View("quick")!), w.Main), end);
        w.Main.MouseUp(end, MouseButton.Left);
        Pump(w.Main);
        var floating = (Window)w.Tools.Root.Windows!.Single().Host!;
        Pump(floating);
        Assert.AreSame(quick.Owner, recent.Owner);
        Assert.AreSame(floating, TopLevel.GetTopLevel(w.Tools.View("quick")!));
        var origin = floating.Position;
        var tab = floating.GetVisualDescendants().OfType<ToolTabStripItem>().Single(t => t.DataContext == recent);
        var target = w.Tools.View("files")!;
        var finish = floating.PointToClient(w.Main.PointToScreen(Center(target, w.Main)));
        BeginDrag(floating, Center(tab, floating), finish);
        Pump(w.Main);
        var center = w.Main.GetVisualDescendants().OfType<ToolDockGuide>().Single(g => g.Name == "PART_CenterSelector");
        finish = floating.PointToClient(w.Main.PointToScreen(Center(center, w.Main)));
        floating.MouseMove(finish, RawInputModifiers.LeftMouseButton);
        Pump(w.Main);
        Assert.IsGreaterThan(0d, center.PreviewOpacity);
        floating.MouseUp(finish, MouseButton.Left);
        Pump(w.Main);
        Assert.AreSame(recent.Owner, w.Tools.Item("files")!.Owner);
        Assert.AreSame(floating, TopLevel.GetTopLevel(w.Tools.View("quick")!));
        Assert.AreEqual(origin, floating.Position);
        Assert.AreEqual(1, w.Tools.Root.Windows!.Count);
    });

    [TestMethod]
    [DataRow("quick", "pointer")]
    [DataRow("recent", "pointer")]
    [DataRow("files", "pointer")]
    [DataRow("transfers", "pointer")]
    [DataRow("middle", "pointer")]
    [DataRow("recent", "group")]
    [DataRow("quick", "all")]
    public Task DragBottomTabFloatsOnlyPressedPane(string id, string route) => Session.RunOnUiAsync(() =>
    {
        using var w = new Workbench();
        var tools = w.Tools;
        if (id is "files" or "transfers" or "middle")
        {
            tools.Register("middle", () => "Middle", () => new TextBox(), Alignment.Bottom);
            tools.Register("transfers", () => "Transfers", () => new TextBox(), Alignment.Bottom);
            tools.Show("transfers");
            tools.Show("middle");
            tools.Factory.MoveDockable((IDock)tools.Item("files")!.Owner!, tools.Item("middle")!, tools.Item("transfers")!);
            Pump(w.Main);
        }
        var item = tools.Item(id)!;
        var group = (IDock)item.Owner!;
        var before = group.VisibleDockables!.ToArray();
        if (id == "middle") Assert.AreSame(item, before[1]);
        var others = before.Where(t => t != item).ToArray();
        var tab = w.Main.GetVisualDescendants().OfType<ToolTabStripItem>().Single(t => t.DataContext == item);
        var end = new Point(1250, 310);
        BeginDrag(w.Main, Center(tab, w.Main), end);
        // 模拟松手时把标签升级为整组的回退路径，正常的鼠标路径也必须独立通过。
        if (route == "group") tools.Factory.FloatDockable(group);
        if (route == "all") tools.Factory.FloatAllDockables(group.ActiveDockable!);
        w.Main.MouseUp(end, MouseButton.Left);
        Pump(w.Main);
        CollectionAssert.AreEqual(others, group.VisibleDockables!.ToArray());
        Assert.IsTrue(others.Contains(group.ActiveDockable));
        Assert.AreSame(w.Main, TopLevel.GetTopLevel(tools.View(group.ActiveDockable!.Id)!));
        Assert.AreEqual(1, tools.Root.Windows!.Count);
        CollectionAssert.AreEqual(new[] { item }, ((IDock)item.Owner!).VisibleDockables!.ToArray());
        Assert.AreNotSame(w.Main, TopLevel.GetTopLevel(tools.View(id)!));
        w.Return(id);
        CollectionAssert.AreEqual(before, group.VisibleDockables!.ToArray());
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
