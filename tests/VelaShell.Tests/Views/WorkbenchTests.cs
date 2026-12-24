using System.Text.Json;
using Avalonia;
using Avalonia.Interactivity;
using Dock.Model.Core;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Media.Imaging;
using VelaShell.Terminal.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using NSubstitute;
using ReactiveUI;
using ReactiveUI.Primitives.Concurrency;
using VelaShell.Core.Data;
using VelaShell.Core.Localization;
using VelaShell.Core.Models;
using VelaShell.Docking;
using VelaShell.Docking.Controls;
using VelaShell.Localization;
using VelaShell.Infrastructure.Persistence;
using VelaShell.Presentation.ViewModels;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class WorkbenchTests
{
    private static HeadlessUnitTestSession Session => HeadlessUnitTestSession.GetOrStartForAssembly(typeof(WorkbenchTests).Assembly);

    [TestMethod]
    [DataRow(1.0, false)]
    [DataRow(1.25, true)]
    [DataRow(1.5, false)]
    [DataRow(2.0, true)]
    public Task LayoutAndResetRetainTerminal(double scale, bool light) => Session.RunOnUiAsync(() =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var sessions = Substitute.For<ISessionRepository>();
        var settings = Substitute.For<ISettingsService>();
        var profile = new SessionProfile { Name = "api-01" };
        sessions.GetAllSessionsAsync().Returns(new List<SessionProfile>
        {
            profile, new() { Name = "staging" }, new() { Name = "FTP", ConnectionType = ConnectionType.FTP }
        });
        var snapshot = new AppSettings();
        snapshot.TerminalBehavior.OutputRules =
        [
            new() { Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "ERROR", Foreground = 9, Bold = true },
            new() { Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "WARN", Foreground = 11, Background = 4, Enabled = false },
            new() { Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "Password", Action = OutputRuleActions.Respond },
            new() { Scope = OutputRuleScopes.Group, ScopeId = profile.Id, Pattern = "group" },
            new() { Scope = OutputRuleScopes.Global, Pattern = "global" }
        ];
        settings.GetSettingsAsync().Returns(snapshot);
        settings.GetStateAsync().Returns(new AppState());
        var model = new MainWindowViewModel(sessionRepository: sessions, settingsService: settings,
            quickCommands: new QuickCommandsViewModel(Substitute.For<IQuickCommandRepository>()));
        var tree = model.Sidebar.SessionTree = new SessionTreeViewModel(Substitute.For<ISessionRepository>());
        tree.Nodes.Add(new(Guid.NewGuid(), "Production", true) { IsExpanded = true });
        var terminal = new VelaTerminalControl { CursorBlink = false };
        var tab = new TerminalTabViewModel(terminal) { Title = "api-01", ConnectionStatus = SessionStatus.Connected };
        terminal.Feed("user@api-01:~$ "u8.ToArray());
        var document = new TerminalDocument(tab);
        model.Layout.AddDocument(document);
        var window = new MainWindow { DataContext = model, Width = 1200, Height = 760,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Pump(window);
            Frame(window, $"main-{scale}");
            var menu = window.GetVisualDescendants().OfType<Menu>().Single();
            Assert.AreEqual(8, menu.Items.Count);
            var items = menu.Items.OfType<MenuItem>().SelectMany(i => i.Items.OfType<MenuItem>()).ToList();
            Assert.IsTrue(items.Any(i => Equals(i.Header, "复位默认布局")));
            Assert.IsTrue(items.Any(i => Equals(i.Header, "单词着色器")));
            var center = window.GetVisualDescendants().OfType<DockWorkspaceControl>().Single();
            Assert.IsGreaterThan(400, center.Bounds.Width);
            Assert.IsTrue(window.GetVisualDescendants().OfType<SidebarView>().Any());
            var tools = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "工具"));
            var click = tools.TranslatePoint(new Point(tools.Bounds.Width / 2, tools.Bounds.Height / 2), window)!.Value;
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            Assert.IsTrue(tools.IsSubMenuOpen);
            Pump(window);
            var words = tools.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "单词着色器"));
            words.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            tools.IsSubMenuOpen = false;
            Pump(window);
            var widget = window.GetVisualDescendants().OfType<WordColorsView>().Single();
            var connections = widget.GetVisualDescendants().OfType<TreeView>().Single();
            Assert.AreEqual(2, connections.Items.Count);
            var entry = (TreeViewItem)connections.Items[0]!;
            Assert.AreEqual("api-01", entry.Header);
            Assert.AreEqual(2, entry.Items.Count);
            entry.IsExpanded = true;
            Pump(window);
            Frame(window, $"words-{scale}");
            Assert.IsTrue(window.GetVisualDescendants().OfType<WordColorsView>().Any());
            var swatches = entry.GetVisualDescendants().OfType<Button>().Where(b => b.Flyout is Flyout).ToList();
            Assert.HasCount(4, swatches);
            var flyout = (Flyout)swatches[0].Flyout!;
            flyout.ShowAt(swatches[0]);
            Pump(window);
            var choices = ((Grid)flyout.Content!).Children.OfType<Button>().ToArray();
            Assert.HasCount(17, choices);
            choices[6].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(window);
            var rules = snapshot.TerminalBehavior.OutputRules;
            Assert.AreEqual(5, rules[0].Foreground);
            Assert.IsTrue(rules[0].Bold);
            Assert.AreEqual(11, rules[1].Foreground);
            Assert.IsFalse(rules[1].Enabled);
            Assert.IsTrue(rules.Skip(2).All(r => r.Foreground is null));
            _ = settings.Received(1).SaveSettingsAsync(snapshot);
            string? requested = null;
            model.ToolRequested += id => requested = id;
            items.Single(i => Equals(i.Header, "保存当前布局")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(window);
            Assert.AreEqual("save", requested);
            Assert.AreSame(document, model.Layout.ActiveDocument);
            Assert.AreSame(widget, window.GetVisualDescendants().OfType<WordColorsView>().Single());
            items.Single(i => Equals(i.Header, "复位默认布局")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(window);
            Assert.AreSame(center, window.GetVisualDescendants().OfType<DockWorkspaceControl>().Single());
            Assert.AreSame(document, model.Layout.ActiveDocument);
            Assert.IsFalse(window.GetVisualDescendants().OfType<WordColorsView>().Any());
            if (scale == 1)
            {
                var terminalView = window.GetVisualDescendants().OfType<TerminalTabView>().Single();
                terminalView.OpenSearch();
                Pump(window);
                var search = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SearchBox" &&
                    b.GetVisualAncestors().OfType<ToolControl>().Any() && !b.GetVisualAncestors().OfType<QuickCommandsView>().Any());
                Assert.IsTrue(search.IsFocused, $"Focus: {window.FocusManager?.GetFocusedElement()}");
                search.Text = "user";
                Frame(window, "search");
                search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Pump(window);
                Assert.IsNull(TopLevel.GetTopLevel(search));
                model.FileBrowser.IsVisible = true;
                Pump(window);
                var files = window.GetVisualDescendants().OfType<FileBrowserView>().Single();
                Assert.IsTrue(files.GetVisualAncestors().OfType<ToolControl>().Any());
                Frame(window, "files");
                model.FileBrowser.IsVisible = false;
                Pump(window);
                Assert.IsNull(TopLevel.GetTopLevel(files));
                window.Width = 800;
                window.Height = 500;
                model.Commands.Execute("tools.words");
                Pump(window);
                Frame(window, "small");
                Assert.IsGreaterThan(330, center.Bounds.Width);
            }
        }
        finally { window.ForceClose(); }
    });

    [TestMethod]
    public Task SaveRestoreFloatingPinnedAndGroupedTools() => Session.RunOnUiAsync(async () =>
    {
        var store = Substitute.For<IAppDataStore>();
        var host = new DockControl();
        var window = new Window { Content = host, Width = 1100, Height = 720 };
        var terminal = new TextBox { Text = "running" };
        using var workspace = new ToolWorkspace(host, terminal, store);
        foreach (string name in new[] { "explorer", "quick", "recent", "files", "words" })
            workspace.Register(name, () => name, () => new TextBlock { Text = name });
        workspace.Apply(ToolWorkspace.Default(true));
        window.Show();
        try
        {
            Pump(window);
            workspace.Show("recent");
            workspace.Show("words");
            Pump(window);
            workspace.Factory.PinDockable(workspace.Item("words")!);
            workspace.Factory.FloatDockable(workspace.Item("files")!);
            Pump(window);
            workspace.SaveNow();
            _ = store.Received(1).UpsertAsync("windowLayout", "toolWorkspace.v1",
                Arg.Is<ToolLayout>(layout => layout.Windows.Count == 1 && layout.Pins.Single().Id == "words"));
            var saved = workspace.Capture();
            Assert.AreEqual("words", saved.Pins.Single().Id);
            Assert.AreEqual(Alignment.Right, saved.Pins.Single().Edge);
            Assert.AreEqual(1, saved.Windows.Count);
            var json = JsonSerializer.Serialize(saved);
            Assert.IsFalse(json.Contains("running"));
            Assert.IsTrue(json.Contains("files"));
            workspace.Reset(true);
            Pump(window);
            Assert.IsFalse(workspace.IsOpen("words"));
            Assert.AreEqual(0, workspace.Capture().Windows.Count);
            var roundtrip = JsonSerializer.Deserialize<ToolLayout>(json);
            store.GetAsync<ToolLayout>("windowLayout", "toolWorkspace.v1").Returns(roundtrip);
            await workspace.RestoreAsync();
            Pump(window);
            Assert.AreEqual("words", workspace.Capture().Pins.Single().Id);
            Assert.AreEqual(1, workspace.Capture().Windows.Count);
            Assert.IsTrue(workspace.Factory.IsDockablePinned(workspace.Item("words")!, workspace.Root));
            Assert.AreSame(workspace.Item("recent"), ((IDock)workspace.Item("quick")!.Owner!).ActiveDockable);
            Assert.AreSame(window, TopLevel.GetTopLevel(terminal));
            workspace.Show("words");
            Pump(window);
            workspace.Close("words");
            workspace.Close("files");
            Pump(window);
            Assert.IsFalse(workspace.IsOpen("words"));
            Assert.IsFalse(workspace.IsOpen("files"));
            workspace.Show("files");
            Pump(window);
            Assert.IsTrue(workspace.IsOpen("files"));
            Assert.AreEqual(1, workspace.Capture().Windows.Count);
            Assert.AreSame(window, TopLevel.GetTopLevel(terminal));
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task ResetKeepsRunningToolsAndRejectsCorruptSavedGeometry() => Session.RunOnUiAsync(async () =>
    {
        var host = new DockControl();
        var store = Substitute.For<IAppDataStore>();
        var window = new Window { Content = host, Width = 950, Height = 560 };
        var live = new DockToolView();
        int opened = 0, closed = 0;
        live.Opened += (_, _) => opened++;
        live.Closed += (_, _) => closed++;
        using var workspace = new ToolWorkspace(host, new TextBox(), store);
        const string id = "monitor.some-host";
        workspace.Register(id, () => "Monitor", () => live, Alignment.Bottom, persistent: false);
        workspace.Apply(ToolWorkspace.Default(false));
        window.Show();
        try
        {
            Pump(window);
            workspace.Show(id);
            Pump(window);
            Assert.IsFalse(JsonSerializer.Serialize(workspace.Capture()).Contains("some-host"));
            var root = workspace.Root;
            store.GetAsync<ToolLayout>("windowLayout", "toolWorkspace.v1").Returns(new ToolLayout { Tabs = ["missing"] });
            await workspace.RestoreAsync();
            Assert.AreSame(root, workspace.Root);
            workspace.Reset(false);
            Pump(window);
            Assert.AreEqual(0, closed);
            Assert.IsFalse(workspace.IsOpen(id));
            workspace.Show(id);
            Pump(window);
            Assert.AreSame(live, workspace.View(id));
            Assert.AreEqual(1, opened);
            workspace.Close(id);
            Assert.AreEqual(1, closed);
            _ = store.Received().UpsertAsync("windowLayout", "toolWorkspace.v1", Arg.Any<ToolLayout>());
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task DoubleClickHeaderFloatsAndRedocksTheTool() => Session.RunOnUiAsync(() =>
    {
        var host = new DockControl();
        var window = new Window { Content = host, Width = 980, Height = 640 };
        var explorer = new TextBox { Text = "explorer" };
        using var workspace = new ToolWorkspace(host, new TextBox(), null);
        workspace.Register("explorer", () => "Explorer", () => explorer, Alignment.Left);
        workspace.Apply(ToolWorkspace.Default(false));
        window.Show();
        try
        {
            Pump(window);
            DoubleClickGrip(window);
            Assert.AreEqual(1, workspace.Capture().Windows.Count);
            var floating = (Window)TopLevel.GetTopLevel(explorer)!;
            Assert.AreNotSame(window, floating);
            Frame(floating, "floating");
            DoubleClickGrip(floating);
            Pump(window);
            Assert.AreEqual(0, workspace.Capture().Windows.Count);
            Assert.AreSame(window, TopLevel.GetTopLevel(explorer));
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task PersistAndReopenToolsAndProfileHighlights() => Session.RunOnUiAsync(async () =>
    {
        var previous = RxSchedulers.MainThreadScheduler;
        RxSchedulers.MainThreadScheduler = new AvaloniaScheduler(Dispatcher.UIThread);
        string root = Path.Combine(AppContext.BaseDirectory, "workbench-tests", Guid.NewGuid().ToString("N"));
        var profile = new SessionProfile { Name = "offline" };
        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAllSessionsAsync().Returns(new List<SessionProfile> { profile });
        var rule = new OutputRule
        {
            Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "ERR", Foreground = 1, Background = 2
        };
        var host = new DockControl();
        var window = new Window { Content = host, Width = 1100, Height = 660 };
        window.Show();
        try
        {
            using (var engine = SonnetDbTestTemplate.Open(root))
            {
                var settings = new SonnetDbSettingsService(engine);
                var snapshot = await settings.GetSettingsAsync();
                snapshot.TerminalBehavior.OutputRules = [rule];
                await settings.SaveSettingsAsync(snapshot);
                var model = new MainWindowViewModel(settingsService: settings, sessionRepository: sessions);
                var colors = model.CreateWordColors();
                var first = new VelaTerminalControl();
                var second = new VelaTerminalControl();
                foreach (var terminal in new[] { first, second })
                    model.Layout.AddDocument(new TerminalDocument(new TerminalTabViewModel(terminal) { Profile = profile }));
                var changed = await colors.ChangeAsync(profile.Id, rule.Id, true, 13);
                Assert.IsTrue(changed);
                changed = await colors.ChangeAsync(profile.Id, rule.Id, false, null);
                Assert.IsTrue(changed);
                var rejected = await colors.ChangeAsync(Guid.NewGuid(), rule.Id, true, 12);
                Assert.IsFalse(rejected);
                Pump(window);
                foreach (var terminal in new[] { first, second })
                {
                    var style = terminal.OutputRules.Highlights.Single(r => r.Id == rule.Id).Style;
                    Assert.AreEqual((sbyte)13, style.Foreground);
                    Assert.AreEqual((sbyte)-1, style.Background);
                }

                using var workspace = new ToolWorkspace(host, new TextBlock(), new SonnetDbAppDataStore(engine));
                workspace.Register("words", () => "Words", () => new TextBlock());
                workspace.Apply(ToolWorkspace.Default(false));
                await workspace.RestoreAsync();
                workspace.Show("words");
                Pump(window);
                workspace.Factory.PinDockable(workspace.Item("words")!);
            }

            using (var engine = SonnetDbTestTemplate.Open(root))
            {
                var settings = new SonnetDbSettingsService(engine);
                var saved = await settings.GetSettingsAsync();
                var stored = saved.TerminalBehavior.OutputRules.Single(r => r.Id == rule.Id);
                Assert.AreEqual(13, stored.Foreground);
                Assert.IsNull(stored.Background);
                using var workspace = new ToolWorkspace(host, new TextBlock(), new SonnetDbAppDataStore(engine));
                workspace.Register("words", () => "Words", () => new TextBlock());
                workspace.Apply(ToolWorkspace.Default(false));
                await workspace.RestoreAsync();
                Pump(window);
                Assert.IsTrue(workspace.IsOpen("words"));
                Assert.AreEqual(Alignment.Right, workspace.Capture().Pins.Single().Edge);
            }
        }
        finally
        {
            window.Close();
            RxSchedulers.MainThreadScheduler = previous;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    });

    private static void DoubleClickGrip(Window window)
    {
        Pump(window);
        var header = window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "PART_Grip");
        var point = header.TranslatePoint(new Point(25, header.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        for (int i = 0; i < 2; i++)
        {
            window.MouseDown(point, MouseButton.Left);
            if (window.IsVisible) window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Frame(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.IsNotNull(frame);
        if (Environment.GetEnvironmentVariable("VELA_WORKBENCH_FRAMES") is { } path)
            frame.Save(Path.Combine(path, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
