using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NSubstitute;
using VelaShell.Controls;
using VelaShell.Core.Data;
using VelaShell.Core.Localization;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Docking;
using VelaShell.Localization;
using VelaShell.Services;
using VelaShell.Terminal.Rendering;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

/// <summary>
/// 命令历史面板按连接分组，支持搜索、按主机和成败筛选、插入到当前活动终端。
/// 覆盖停靠与浮动、键鼠操作、多语言布局和历史刷新时的选择与滚动位置。
/// </summary>
[TestClass]
[TestCategory("CommandHistory")]
public sealed class CommandHistoryWindowUiTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(CommandHistoryWindowUiTests).Assembly);

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Web = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Db = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>四条:web 上两条(一条失败)、db 上一条、本地 PowerShell 一条。</summary>
    private static GlobalCommandHistoryService Sample()
    {
        var history = new GlobalCommandHistoryService(null, Timeout.InfiniteTimeSpan);
        GlobalCommandHistoryEntry restart = history.Record("sudo systemctl restart nginx", "ops@web-1", Web, "/etc/nginx", T0)!;
        history.Complete(restart, 0, TimeSpan.FromSeconds(2));
        GlobalCommandHistoryEntry test = history.Record("nginx -t", "ops@web-1", Web, "/etc/nginx", T0.AddMinutes(1))!;
        history.Complete(test, 1, TimeSpan.FromMilliseconds(80));
        history.Record("psql -c 'select 1'", "pg@db-1", Db, "/var/lib/postgresql", T0.AddMinutes(2));
        history.Record("Get-Process nginx", "PowerShell", null, "C:\\Users\\me", T0.AddMinutes(3));
        return history;
    }

    private static string[] Commands(CommandHistoryViewModel vm) => [.. vm.Rows.Select(row => row.Command)];

    [TestMethod]
    public void Search_IsCaseInsensitive_AndEveryWordMustMatch()
    {
        using var vm = new CommandHistoryViewModel(Sample(), () => null, _ => true);

        Assert.AreSequenceEqual(
            new[] { "Get-Process nginx", "psql -c 'select 1'", "nginx -t", "sudo systemctl restart nginx" }, Commands(vm),
            "最新的在最上面");

        vm.SearchText = "NGINX";
        Assert.HasCount(3, vm.Rows);

        vm.SearchText = "  restart   NGINX ";
        Assert.AreSequenceEqual(new[] { "sudo systemctl restart nginx" }, Commands(vm), "两个词都得命中");

        vm.SearchText = "nginx db-1";
        Assert.IsEmpty(vm.Rows);
        Assert.IsTrue(vm.IsEmpty);

        vm.SearchText = "postgresql";
        Assert.AreSequenceEqual(new[] { "psql -c 'select 1'" }, Commands(vm), "目录里命中也算");
    }

    [TestMethod]
    public void Filters_CurrentHost_AndFailedOnly()
    {
        CommandOrigin? current = new CommandOrigin("ops@web-1", Web, null);
        using var vm = new CommandHistoryViewModel(Sample(), () => current, _ => true);

        vm.ScopeIndex = CommandHistoryViewModel.ScopeCurrentHost;
        Assert.AreSequenceEqual(new[] { "nginx -t", "sudo systemctl restart nginx" }, Commands(vm));

        vm.OnlyFailed = true;
        Assert.AreSequenceEqual(new[] { "nginx -t" }, Commands(vm), "退出码未知的不算失败");

        vm.ScopeIndex = CommandHistoryViewModel.ScopeAllHosts;
        Assert.AreSequenceEqual(new[] { "nginx -t" }, Commands(vm));

        // 本地终端按 shell 名认主机。
        current = new CommandOrigin("PowerShell", null, null);
        vm.OnlyFailed = false;
        vm.ScopeIndex = CommandHistoryViewModel.ScopeCurrentHost;
        Assert.AreSequenceEqual(new[] { "Get-Process nginx" }, Commands(vm));

        // 没有活动终端:「当前会话」筛不出东西,状态行说明原因。
        current = null;
        vm.Refresh();
        Assert.IsEmpty(vm.Rows);
    }

    [TestMethod]
    public void NewHistory_RefreshesTheList_AndKeepsTheSelection()
    {
        GlobalCommandHistoryService history = Sample();
        using var vm = new CommandHistoryViewModel(history, () => null, _ => true);
        vm.SelectedRow = vm.Rows.Single(row => row.Command == "nginx -t");

        history.Record("nginx -s reload", "ops@web-1", Web, null, T0.AddMinutes(4));

        Assert.AreEqual("nginx -s reload", vm.Rows[0].Command);
        Assert.AreEqual("nginx -t", vm.SelectedRow?.Command);
    }

    [TestMethod]
    public void Insert_WritesTheSelectedCommand()
    {
        var inserted = new List<string>();
        using var vm = new CommandHistoryViewModel(Sample(), () => null, command =>
        {
            inserted.Add(command);
            return true;
        });

        Assert.IsFalse(vm.InsertSelected(), "没选中时什么都不写");
        vm.SelectedRow = vm.Rows[^1];
        Assert.IsTrue(vm.InsertSelected());

        Assert.AreSequenceEqual(new[] { "sudo systemctl restart nginx" }, inserted.ToArray());
    }

    [TestMethod]
    public Task Window_ShowsTheFilteredRows_AndMarksFailures() => Session.RunOnUiAsync(() =>
    {
        var vm = new CommandHistoryViewModel(Sample(), () => null, _ => true);
        var window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TreeView tree = window.Pane.FindControl<TreeView>("HistoryTree")!;
            Assert.AreEqual(3, tree.ItemCount);
            Assert.AreEqual("PowerShell", vm.Groups[0].Title);
            Assert.IsTrue(vm.Groups[0].IsExpanded);
            Assert.IsFalse(vm.Groups[1].IsExpanded);

            window.Pane.FindControl<TextBox>("SearchBox")!.Text = "nginx -T";
            Dispatcher.UIThread.RunJobs();

            Assert.AreEqual("nginx -T", vm.SearchText, "搜索框双向绑定到视图模型");
            window.UpdateLayout();
            Assert.AreEqual(1, tree.ItemCount);
            Assert.IsTrue(vm.Groups[0].IsExpanded);
            var row = vm.Groups[0].Children.Single();
            Assert.IsTrue(tree.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == row.Command && t.IsEffectivelyVisible));
            Assert.AreEqual("1", row.ExitCode);
            Assert.IsTrue(row.IsFailure);
            Assert.AreEqual("80 ms", row.Duration);
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    public void GroupsUseProfileIdentityAndRestoreExpansionAfterFiltering()
    {
        var history = Sample();
        var profile = new SessionProfile { Id = Web, Name = "Production" };
        history.Record("nginx -t", "ops@web-1", Web, null, T0.AddMinutes(4));
        history.Record("ls", "ops@web-1", Guid.NewGuid(), null, T0.AddMinutes(5));
        history.Record("dir", "PowerShell", null, null, T0.AddMinutes(6));
        using var vm = new CommandHistoryViewModel(history, () => new("ops@web-1", Web, null),
            _ => true, () => [profile]);

        Assert.HasCount(4, vm.Groups);
        Assert.AreEqual("Production · ops@web-1", vm.Groups[0].Title);
        Assert.AreEqual("PowerShell", vm.Groups[1].Title);
        Assert.AreEqual("ops@web-1", vm.Groups[2].Title);
        Assert.AreEqual("pg@db-1", vm.Groups[3].Title);
        Assert.HasCount(2, vm.Groups[1].Children);
        Assert.HasCount(3, vm.Groups[0].Children);
        Assert.IsTrue(vm.Groups[0].Children[0].Entry.Seq > vm.Groups[0].Children[1].Entry.Seq);
        Assert.IsTrue(vm.Groups[0].IsExpanded);
        Assert.IsTrue(vm.Groups.Skip(1).All(g => !g.IsExpanded));

        vm.Groups[0].IsExpanded = false;
        vm.Groups[1].IsExpanded = true;
        vm.SearchText = "PROD nginx /etc";
        Assert.HasCount(1, vm.Groups);
        Assert.HasCount(2, vm.Groups[0].Children);
        Assert.IsTrue(vm.Groups[0].IsExpanded);
        vm.OnlyFailed = true;
        Assert.AreEqual("nginx -t", vm.Groups.Single().Children.Single().Command);
        vm.SearchText = "";
        vm.OnlyFailed = false;
        Assert.IsFalse(vm.Groups[0].IsExpanded);
        Assert.IsTrue(vm.Groups[1].IsExpanded);
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Frame(Window window, string name)
    {
        Pump(window);
        using var frame = window.CaptureRenderedFrame();
        Assert.IsNotNull(frame);
        if (Environment.GetEnvironmentVariable("VELA_HISTORY_FRAMES") is { } path)
            frame.Save(Path.Combine(path, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static void Click(Window window, Control control, int times = 1)
    {
        Point at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        for (int i = 0; i < times; i++)
        {
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Pump(window);
        }
    }

    private static TextBlock Label(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == text);

    [TestMethod]
    public Task ColumnDragKeepsRowsAndNeighboursAlignedAndRestoresOnReopen() => Session.RunOnUiAsync(() =>
    {
        using var vm = new CommandHistoryViewModel(Sample(), () => new("ops@web-1", Web, null), _ => true);
        var data = Substitute.For<IAppDataStore>();
        Dictionary<string, double>? saved = new() { ["unknown"] = 44, ["time"] = -20, ["directory"] = double.NaN };
        data.GetAsync<Dictionary<string, double>>("windowLayout", "columns.commandHistory")
            .Returns(_ => Task.FromResult<Dictionary<string, double>?>(saved));
        data.UpsertAsync("windowLayout", "columns.commandHistory", Arg.Any<Dictionary<string, double>>())
            .Returns(call => { saved = call.Arg<Dictionary<string, double>>(); return Task.CompletedTask; });
        var previous = FilePaneLayoutMemory.StoreResolver;
        var window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm, Width = 920, Height = 320 };
        try
        {
            var store = new WindowLayoutStore(data);
            FilePaneLayoutMemory.StoreResolver = () => store;
            window.Show();
            Pump(window);
            var table = window.Pane.FindControl<ColumnTable>("TableScroll")!;
            var header = table.GetVisualDescendants().OfType<ColumnGrid>().Single(g => g.IsHeader);
            var grips = header.Children.OfType<ColumnGrip>().ToArray();
            Assert.HasCount(5, grips);
            var columns = header.ColumnDefinitions;
            double command = columns[0].ActualWidth, time = columns[1].ActualWidth, duration = columns[4].ActualWidth;
            Assert.IsGreaterThan(64, time);
            void Drag(Control grip, int delta)
            {
                Point from = grip.TranslatePoint(new Point(3, grip.Bounds.Height / 2), window)!.Value;
                Point to = from + new Point(delta, 0);
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left);
                window.MouseMove(to);
                window.MouseUp(to, MouseButton.Left);
                Pump(window);
            }
            Drag(grips[0], 125);
            Assert.AreEqual(command + 125, columns[0].ActualWidth, 1);
            Assert.AreEqual(time, columns[1].ActualWidth);
            Assert.AreEqual(duration, columns[4].ActualWidth);
            Assert.IsGreaterThan(table.Viewport.Width, table.Extent.Width);
            table.Offset = new Vector(table.Extent.Width, 0);
            Pump(window);
            Drag(grips[4], -18);
            Assert.AreEqual(duration - 18, columns[4].ActualWidth, 1);
            Assert.HasCount(2, saved!);
            Assert.AreEqual(columns[0].Width.Value, saved!["command"], 1);
            Assert.AreEqual(columns[4].Width.Value, saved["duration"], 1);
            var row = Label(window, "nginx -t").FindAncestorOfType<ColumnGrid>()!;
            Assert.AreEqual(header.TranslatePoint(default, window)!.Value.X, row.TranslatePoint(default, window)!.Value.X, 1);
            Assert.AreSequenceEqual(columns.Select(c => c.ActualWidth).ToArray(), row.ColumnDefinitions.Select(c => c.ActualWidth).ToArray());
            Frame(window, "resized-history");
            window.Close();

            store = new WindowLayoutStore(data);
            window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm, Width = 760, Height = 320 };
            window.Show();
            Pump(window);
            var reopened = window.GetVisualDescendants().OfType<ColumnGrid>().Single(g => g.IsHeader);
            Assert.AreEqual(command + 125, reopened.ColumnDefinitions[0].ActualWidth, 1);
            Assert.AreEqual(duration - 18, reopened.ColumnDefinitions[4].ActualWidth, 1);
            Assert.IsLessThan(time, reopened.ColumnDefinitions[1].ActualWidth);
        }
        finally
        {
            window.Close();
            FilePaneLayoutMemory.StoreResolver = previous;
        }
    });

    [TestMethod]
    public Task ColumnAutoFitUsesCollapsedRowsAndRespectsDisabledContent() => Session.RunOnUiAsync(() =>
    {
        var history = Sample();
        history.Record(new string('M', 96), "ops@web-1", Web, "/srv", T0.AddHours(1));
        using var vm = new CommandHistoryViewModel(history, () => null, _ => true);
        var window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm, Width = 780, Height = 320 };
        window.Show();
        try
        {
            Pump(window);
            Click(window, Label(window, "ops@web-1"));
            var table = window.Pane.FindControl<ColumnTable>("TableScroll")!;
            var header = table.GetVisualDescendants().OfType<ColumnGrid>().Single(g => g.IsHeader);
            var grip = header.Children.OfType<ColumnGrip>().First();
            double original = header.ColumnDefinitions[0].ActualWidth;
            table.IsEnabled = false;
            Pump(window);
            Click(window, grip, 2);
            Assert.AreEqual(original, header.ColumnDefinitions[0].ActualWidth);
            table.IsEnabled = true;
            Pump(window);
            Click(window, header.Children.OfType<ColumnGrip>().ElementAt(1));
            Click(window, grip, 2);
            Assert.IsGreaterThan(original + 200, header.ColumnDefinitions[0].ActualWidth);
            Assert.IsFalse(vm.Groups.Single(g => g.Title == "ops@web-1").IsExpanded);
            Assert.IsNull(vm.SelectedRow);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task OnlyDoubleClickingACommandInsertsItOnce() => Session.RunOnUiAsync(() =>
    {
        var log = new List<string>();
        var history = Sample();
        var vm = new CommandHistoryViewModel(history, () => new("ops@web-1", Web, null),
            value => { log.Add(value); return true; });
        var window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm, Width = 920, Height = 320 };
        window.Show();
        try
        {
            Frame(window, "groups");
            Click(window, Label(window, "nginx -t"));
            Assert.AreEqual("nginx -t", vm.SelectedRow?.Command);
            Assert.IsTrue(window.Pane.FindControl<Button>("InsertButton")!.IsEnabled);
            Click(window, Label(window, "PowerShell"));
            Assert.IsTrue(vm.Groups[1].IsExpanded);
            Assert.IsFalse(vm.HasSelection);
            Assert.IsFalse(window.Pane.FindControl<Button>("CopyButton")!.IsEnabled);
            Assert.IsEmpty(log);
            Click(window, Label(window, "Get-Process nginx"), 2);
            Assert.AreSequenceEqual(new[] { "Get-Process nginx" }, log);
            Click(window, Label(window, "ops@web-1"), 2);
            Assert.HasCount(1, log);
            Assert.IsFalse(vm.HasSelection);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    [DataRow(544)]
    [DataRow(10000)]
    public Task LargeHistoryOnlyRealizesVisibleCommands(int count) => Session.RunOnUiAsync(() =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var history = new GlobalCommandHistoryService(null, Timeout.InfiniteTimeSpan);
        for (int i = 0; i < count; i++)
            history.Record($"git show {i}", "dev@10.0.0.10", Web, "/home/dev/repo", T0.AddSeconds(i));
        var vm = new CommandHistoryViewModel(history, () => null, _ => false,
            () => [new SessionProfile { Id = Web, Name = "开发服务器" }]);
        var window = new ToolTestWindow<CommandHistoryWindow>
        {
            DataContext = vm, Width = 920, Height = 274, RequestedThemeVariant = ThemeVariant.Light
        };
        window.Show();
        try
        {
            Frame(window, $"history-{count}");
            var tree = window.Pane.FindControl<TreeView>("HistoryTree")!;
            int realized = tree.GetVisualDescendants().OfType<TreeViewItem>().Count();
            Assert.IsTrue(realized is > 1 and < 100, $"Realized {realized} nodes out of {count}");
            var scroll = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.IsTrue(scroll.Extent.Height > count * 20);
            scroll.Offset = new Vector(0, 420);
            Pump(window);
            var selected = vm.Groups[0].Children[17];
            vm.SelectedRow = selected;
            Pump(window);
            var offset = scroll.Offset;
            history.Complete(selected.Entry, 1, TimeSpan.FromMilliseconds(90));
            Pump(window);
            Assert.AreEqual(selected.Entry.Seq, vm.SelectedRow?.Entry.Seq);
            Assert.AreEqual("1", vm.SelectedRow?.ExitCode);
            Assert.AreEqual(offset.Y, scroll.Offset.Y, 1);
            history.Record("echo added", "dev@10.0.0.10", Web, null, T0.AddSeconds(count));
            Pump(window);
            Assert.AreEqual(selected.Entry.Seq, vm.SelectedRow?.Entry.Seq);
            Assert.AreEqual(offset.Y, scroll.Offset.Y, 1);
            scroll.ScrollToEnd();
            Pump(window);
            Assert.IsNotNull(Label(window, count == GlobalCommandHistoryService.MaxEntries ? "git show 1" : "git show 0"));
            vm.SearchText = "show 231";
            Pump(window);
            Assert.IsTrue(vm.Groups.Single().Children.All(item => item.Command.Contains("231", StringComparison.Ordinal)));
            Assert.IsNotNull(Label(window, vm.Rows[0].Command));
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task SearchKeyboardOpensTheFirstGroupAndTargetsOnlyCommands() => Session.RunOnUiAsync(() =>
    {
        var log = new List<string>();
        var vm = new CommandHistoryViewModel(Sample(), () => new("ops@web-1", Web, null),
            command => { log.Add(command); return true; });
        var window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm };
        window.Show();
        try
        {
            Pump(window);
            var search = window.Pane.FindControl<TextBox>("SearchBox")!;
            Click(window, Label(window, "ops@web-1"));
            Assert.IsFalse(vm.Groups[0].IsExpanded);
            search.Focus();
            Press(Key.Down, PhysicalKey.ArrowDown);
            Assert.IsTrue(vm.Groups[0].IsExpanded);
            Assert.AreEqual("nginx -t", vm.SelectedRow?.Command);
            Assert.IsFalse(search.IsFocused);
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.AreSequenceEqual(new[] { "nginx -t" }, log);
            search.Focus();
            search.Text = "postgresql";
            Pump(window);
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.AreSequenceEqual(new[] { "nginx -t", "psql -c 'select 1'" }, log);
            search.Text = "no match";
            Pump(window);
            Press(Key.Enter, PhysicalKey.Enter);
            Assert.HasCount(2, log);
            Press(Key.Escape, PhysicalKey.Escape);
            Assert.IsFalse(window.IsVisible);
        }
        finally { window.Close(); }

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            if (!window.IsVisible) return;
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(window);
        }
    });

    [TestMethod]
    [DataRow(1d, false)]
    [DataRow(1d, true)]
    [DataRow(1.25, false)]
    [DataRow(1.25, true)]
    [DataRow(1.5, false)]
    [DataRow(1.5, true)]
    [DataRow(2d, false)]
    [DataRow(2d, true)]
    public Task ToolbarShrinksThenWrapsAndReturnsToOneLine(double scale, bool light) => Session.RunOnUiAsync(() =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var vm = new CommandHistoryViewModel(Sample(), () => new("ops@web-1", Web, null), _ => false,
            () => [new SessionProfile { Id = Web, Name = "开发服务器" }]);
        var window = new ToolTestWindow<CommandHistoryWindow>
        {
            DataContext = vm, Width = 920, Height = 320,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark
        };
        window.Show();
        try
        {
            window.SetRenderScaling(scale);
            foreach (var (size, width) in new[] { (12, 920), (12, 480), (12, 256), (24, 920), (24, 600), (24, 340), (12, 920) })
            {
                window.Width = width;
                MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions { UiFontSize = size });
                Frame(window, $"bar-{scale}-{light}-{size}-{width}");
                var pane = window.Pane;
                UiFontSettingsTests.AssertUniformText(window, size);
                Control[] items = [.. new[] { "SearchBox", "ScopeBox", "FailedOnly", "ClearButton", "CopyButton", "InsertButton" }
                    .Select(name => pane.FindControl<Control>(name)!)];
                var positions = items.Select(c => c.TranslatePoint(default, pane)!.Value).ToList();
                Assert.IsTrue(positions[0].Y <= 5);
                double previous = 0, previousY = 0;
                int rows = 0;
                for (int i = 0; i < items.Length; i++)
                {
                    var pt = positions[i];
                    double center = pt.Y + items[i].Bounds.Height / 2;
                    if (center > previousY + 2)
                    {
                        rows++;
                        previous = 0;
                        previousY = center;
                    }
                    Assert.IsTrue(items[i].IsEffectivelyVisible && items[i].Bounds.Width > 0);
                    Assert.IsTrue(pt.X + items[i].Bounds.Width <= pane.Bounds.Width - 7, items[i].Name);
                    Assert.IsTrue(pt.X >= previous - 1, items[i].Name);
                    Assert.AreEqual(previousY, center, 2);
                    previous = pt.X + items[i].Bounds.Width;
                }
                Assert.AreEqual(width <= 340, rows > 1, $"Width {width}, size {size}");
                Assert.AreEqual(width == 920 && size == 12,
                    pane.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Classes.Contains("action-label") && t.IsEffectivelyVisible));
                Assert.AreEqual(pane.Bounds.Width - 8, previous, 2, $"Width {width}, size {size}");
            }
        }
        finally
        {
            window.Close();
            MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions());
        }
    });

    [TestMethod]
    public Task CopyAndClearUseTheSelectedCommandAndConfirmAllHosts() => Session.RunOnUiAsync(async () =>
    {
        var history = Sample();
        var vm = new CommandHistoryViewModel(history, () => null, _ => false);
        var window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm };
        window.Show();
        try
        {
            Pump(window);
            Click(window, Label(window, "Get-Process nginx"));
            Click(window, window.Pane.FindControl<Button>("CopyButton")!);
            var copied = await window.Clipboard!.TryGetTextAsync();
            Assert.AreEqual("Get-Process nginx", copied);
            Click(window, window.Pane.FindControl<Button>("InsertButton")!);
            Assert.AreEqual(Strings.Get("CommandHistory_NoTerminal"), vm.StatusText);

            vm.SearchText = "postgresql";
            Pump(window);
            foreach (string name in new[] { "CancelButton", "ConfirmButton" })
            {
                Click(window, window.Pane.FindControl<Button>("ClearButton")!);
                var confirm = window.OwnedWindows.OfType<MessageDialog>().Single();
                confirm.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(window);
                Assert.HasCount(name == "CancelButton" ? 4 : 0, history.Entries);
            }
            Assert.IsEmpty(vm.Groups);
            Assert.IsFalse(vm.HasSelection);
            Assert.IsFalse(vm.HasAnyHistory);
            Assert.AreEqual(Strings.Get("CommandHistory_Empty"), vm.EmptyText);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task WorkbenchFollowsActiveTerminalAcrossDockAndFloat() => Session.RunOnUiAsync(async () =>
    {
        var repository = Substitute.For<ISessionRepository>();
        var profiles = new List<SessionProfile> { new() { Id = Web, Name = "Production", Host = "web-1" } };
        repository.GetAllGroupsAsync().Returns(new List<ServerGroup>());
        repository.GetAllSessionsAsync().Returns(profiles);
        var host = new MainWindowViewModel(sessionRepository: repository);
        await host.RefreshSessionTreeAsync();
        var active = new VelaTerminalControl { CursorBlink = false };
        var other = new VelaTerminalControl { CursorBlink = false };
        var sent = new List<byte>();
        var wrong = new List<byte>();
        active.TypedInput += sent.AddRange;
        other.TypedInput += wrong.AddRange;
        var web = new TerminalDocument(new TerminalTabViewModel(active)
        {
            Title = "Web", Profile = new SessionProfile { Id = Web, Username = "ops", Host = "web-1" },
            ConnectionStatus = SessionStatus.Connected
        });
        var db = new TerminalDocument(new TerminalTabViewModel(other)
        {
            Title = "Db", Profile = new SessionProfile { Id = Db, Username = "pg", Host = "db-1" },
            ConnectionStatus = SessionStatus.Connected
        });
        host.Layout.AddDocument(db);
        host.Layout.AddDocument(web);
        host.GlobalCommandHistory.Record("pwd", "ops@web-1", Web, "/home/ops", T0);
        host.GlobalCommandHistory.Record("whoami", "pg@db-1", Db, null, T0.AddSeconds(1));
        var window = new MainWindow { DataContext = host, Width = 1440, Height = 900 };
        window.Show();
        try
        {
            Pump(window);
            host.Commands.Execute("tools.history");
            Frame(window, "docked");
            var pane = window.GetVisualDescendants().OfType<CommandHistoryWindow>().Single();
            var vm = (CommandHistoryViewModel)pane.DataContext!;
            Assert.AreEqual(Web, vm.Groups[0].Source.ProfileId);
            Assert.AreEqual("Production · ops@web-1", vm.Groups[0].Title);
            profiles.Clear();
            await host.RefreshSessionTreeAsync();
            Pump(window);
            Assert.AreEqual("ops@web-1", vm.Groups[0].Title);
            Click(window, Label(window, "pg@db-1"));
            Click(window, Label(window, "whoami"), 2);
            Assert.AreEqual("whoami", Encoding.UTF8.GetString(sent.ToArray()));
            Assert.IsEmpty(wrong);
            vm.ScopeIndex = CommandHistoryViewModel.ScopeCurrentHost;
            Assert.AreEqual("pwd", vm.Rows.Single().Command);
            host.Layout.ActivateDocument(db);
            Pump(window);
            Assert.AreEqual("whoami", vm.Rows.Single().Command);

            // 沿命令历史内容向上找到本组的拖柄，不依赖其它工具在主窗口的排列。
            var grip = pane.GetVisualAncestors().OfType<Control>()
                .Select(c => c.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Name == "PART_Grip"))
                .First(g => g is not null)!;
            Click(window, grip, 2);
            var floating = (Window)TopLevel.GetTopLevel(pane)!;
            Assert.AreNotSame(window, floating);
            Frame(floating, "floating");
            Assert.AreSame(vm, pane.DataContext);
            Click(floating, Label(floating, "whoami"), 2);
            Assert.AreEqual("whoami", Encoding.UTF8.GetString(wrong.ToArray()));
        }
        finally { window.ForceClose(); }
    });

    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("zh-TW")]
    [DataRow("en-US")]
    [DataRow("ja-JP")]
    [DataRow("ko-KR")]
    public Task LocalizedScopeLeavesSpaceForSearchAndActions(string culture) => Session.RunOnUiAsync(() =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage(culture);
        var vm = new CommandHistoryViewModel(Sample(), () => new("ops@web-1", Web, null), _ => false)
            { ScopeIndex = CommandHistoryViewModel.ScopeCurrentHost };
        var window = new ToolTestWindow<CommandHistoryWindow> { DataContext = vm, Width = 920, Height = 240 };
        window.Show();
        try
        {
            foreach (var (width, size) in new[] { (920, 12), (480, 12), (600, 24), (920, 24), (340, 24) })
            {
                window.Width = width;
                MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions { UiFontSize = size });
                Frame(window, $"localized-{culture}-{width}-{size}");
                var insert = window.Pane.FindControl<Button>("InsertButton")!;
                var search = window.Pane.FindControl<TextBox>("SearchBox")!;
                var scope = window.Pane.FindControl<ComboBox>("ScopeBox")!;
                var statusIcon = window.Pane.FindControl<Border>("StatusIcon")!;
                var status = window.Pane.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("status"));
                Assert.AreNotEqual(status.IsEffectivelyVisible, statusIcon.IsEffectivelyVisible);
                if (width == 340)
                {
                    var scroll = window.Pane.FindControl<ScrollViewer>("TableScroll")!;
                    Assert.IsTrue(scroll.Extent.Width > scroll.Viewport.Width);
                    scroll.Offset = new Vector(scroll.Extent.Width, 0);
                    Pump(window);
                    Assert.IsTrue(scroll.Offset.X > 0);
                }
                Assert.IsTrue(search.Bounds.Width >= 88, $"{size} / {width}");
                Assert.IsTrue(search.Bounds.Right <= scope.Bounds.Left, $"{size} / {width}");
                Assert.AreEqual(window.Pane.Bounds.Width - 8, insert.TranslatePoint(default, window.Pane)!.Value.X + insert.Bounds.Width,
                    2, $"{size} / {width}");
            }
        }
        finally
        {
            window.Close();
            loc.SetLanguage("zh-CN");
            MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions());
        }
    });
}
