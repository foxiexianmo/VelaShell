using System.Text.Json;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Model.Core;
using NSubstitute;
using VelaShell.Controls;
using VelaShell.Core.Data;
using VelaShell.Core.Diagnostics;
using VelaShell.Core.Models;
using VelaShell.Core.Processes;
using VelaShell.Core.Resources;
using VelaShell.Core.Services;
using VelaShell.Docking;
using VelaShell.Terminal.Rendering;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

public sealed partial class WorkbenchTests
{
    private static readonly string[] SessionTools = ["files", "monitor", "processes", "trace", "search"];

    private static TerminalDocument ToolTerminal(string host) => new(new TerminalTabViewModel(new VelaTerminalControl())
    {
        Title = host, Profile = new() { Host = host, Name = host },
        SessionId = Guid.NewGuid(), ConnectionStatus = SessionStatus.Connected
    });

    [TestMethod]
    public Task SessionToolsFollowActiveTerminalWithoutMovingOrReopening() => Session.RunOnUiAsync(async () =>
    {
        var processes = Substitute.For<IRemoteProcessService>();
        var metrics = Substitute.For<ISessionMetricsService>();
        var route = Substitute.For<ITraceRouteService>();
        var first = ToolTerminal("alpha.invalid");
        var second = ToolTerminal("beta.invalid");
        var slow = new TaskCompletionSource<RemoteProcessSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<SessionMetrics?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken processToken = default, monitorToken = default;
        processes.GetSnapshotAsync(first.Terminal.SessionId, Arg.Any<CancellationToken>())
            .Returns(call => { processToken = call.Arg<CancellationToken>(); return slow.Task; });
        metrics.GetMetricsAsync(first.Terminal.SessionId, MetricsScope.Full, Arg.Any<CancellationToken>())
            .Returns(call => { monitorToken = call.Arg<CancellationToken>(); return delayed.Task; });
        processes.GetSnapshotAsync(second.Terminal.SessionId, Arg.Any<CancellationToken>())
            .Returns(new RemoteProcessSnapshot { Processes = [new() { Pid = 42, Name = "beta" }] });
        var model = new MainWindowViewModel(sftpService: FileService(), metricsService: metrics,
            remoteProcessService: processes, traceRouteService: route);
        var window = new MainWindow { DataContext = model, Width = 1400, Height = 850 };
        try
        {
            window.Show();
            Pump(window);
            var tools = window.Workbench!;
            var items = window.GetVisualDescendants().OfType<Menu>().Single().Items.OfType<MenuItem>()
                .SelectMany(parent => parent.Items.OfType<MenuItem>()).ToList();
            foreach (string key in new[] { "Cmd_CommandHistory", "ChannelManager_Title", "Cmd_SftpFileManager", "Cmd_TunnelManager", "Workbench_Words" })
                Assert.IsTrue(items.Single(i => Equals(i.Header, Strings.Get(key))).IsEnabled, key);
            foreach (string key in new[] { "Cmd_ProcessManager", "Monitor_Title", "Trace_Title", "Cmd_FindInTerminal" })
            {
                var menu = items.Single(i => Equals(i.Header, Strings.Get(key)));
                Assert.IsTrue(menu.IsEnabled, key);
                menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(window);
            }
            var views = SessionTools.ToDictionary(id => id, id => tools.View(id)!);
            foreach (var (id, view) in views)
            {
                Assert.IsNotNull(view, id);
                Assert.IsFalse(view.IsEnabled, id);
                Assert.IsTrue(tools.Item(id)!.CanFloat && tools.Item(id)!.CanPin && tools.Item(id)!.CanClose, id);
            }
            Assert.IsTrue(views["search"].GetVisualDescendants().OfType<TextBox>().Any(b => b.IsEffectivelyVisible));
            tools.Factory.FloatDockable(tools.Item("monitor")!);
            tools.Factory.PinDockable(tools.Item("processes")!);
            tools.Show("files");
            Pump(window);
            Frame(window, "offline-tools");
            var nameGrip = views["files"].GetVisualDescendants().OfType<ColumnGrip>().Single(g => g.Tag as string == "name");
            Assert.IsFalse(nameGrip.IsEffectivelyEnabled);
            string snapshot = JsonSerializer.Serialize(tools.Capture());
            Assert.AreEqual(1, tools.Capture().Windows.Count);
            Assert.AreEqual("processes", tools.Capture().Pins.Single().Id);
            Assert.IsEmpty(processes.ReceivedCalls());
            Assert.IsEmpty(route.ReceivedCalls());
            void CheckLayout()
            {
                Pump(window);
                Assert.AreEqual(snapshot, JsonSerializer.Serialize(tools.Capture()));
                foreach (var (id, view) in views) Assert.AreSame(view, tools.View(id), id);
            }

            model.Layout.AddDocument(first);
            await WaitForUi(window, () => model.FileBrowser.Files.Count != 0);
            CheckLayout();
            foreach (var (id, view) in views) Assert.IsTrue(view.IsEnabled, id);
            Assert.IsTrue(nameGrip.IsEffectivelyEnabled);
            Assert.IsTrue(monitorToken.CanBeCanceled && processToken.CanBeCanceled);
            var oldMonitor = (ResourceMonitorWindowViewModel)views["monitor"].DataContext!;
            var oldProcesses = (ProcessManagerViewModel)views["processes"].DataContext!;
            var trace = (TraceRouteViewModel)views["trace"].DataContext!;
            Assert.AreEqual("alpha.invalid", trace.Target);
            Assert.IsFalse(trace.IsRunning);
            Assert.IsEmpty(route.ReceivedCalls());
            Assert.AreEqual(first.Terminal.SessionId, model.FileBrowser.SessionId);
            var browser = model.FileBrowser;
            Frame(window, "connected-tools");
            model.Layout.AddDocument(second);
            CheckLayout();
            Assert.IsTrue(monitorToken.IsCancellationRequested && processToken.IsCancellationRequested);
            Assert.AreEqual(second.Terminal.SessionId, model.FileBrowser.SessionId);
            Assert.AreEqual("beta.invalid", ((TraceRouteViewModel)views["trace"].DataContext!).Target);
            Assert.AreEqual(second.Terminal.SessionId, ((ResourceMonitorWindowViewModel)views["monitor"].DataContext!).SessionId);
            Assert.AreEqual("beta", ((ProcessManagerViewModel)views["processes"].DataContext!).Processes.Single().Name);
            slow.SetResult(new() { Processes = [new() { Pid = 23, Name = "alpha" }] });
            delayed.SetResult(new() { CpuPercent = 90 });
            await Task.Yield();
            CheckLayout();
            Assert.IsEmpty(oldProcesses.Processes);
            Assert.IsFalse(oldMonitor.IsAvailable);
            Assert.AreEqual("beta", ((ProcessManagerViewModel)views["processes"].DataContext!).Processes.Single().Name);

            second.Terminal.ConnectionStatus = SessionStatus.Disconnected;
            CheckLayout();
            foreach (var (id, view) in views)
            {
                Assert.IsFalse(view.IsEnabled, id);
                Assert.IsFalse(tools.Item(id)!.Title!.Contains("beta.invalid"), id);
            }
            Assert.IsEmpty(model.FileBrowser.Files);
            Assert.IsFalse(nameGrip.IsEffectivelyEnabled);
            Assert.IsEmpty(((TraceRouteViewModel)views["trace"].DataContext!).Target);
            Assert.IsEmpty(((ProcessManagerViewModel)views["processes"].DataContext!).Processes);
            Assert.IsNull(model.StatusBar.RemoteFreeSpace);
            second.Terminal.ConnectionStatus = SessionStatus.Connecting;
            second.Terminal.SessionId = Guid.NewGuid();
            Assert.IsFalse(views["files"].IsEnabled);
            second.Terminal.ConnectionStatus = SessionStatus.Connected;
            CheckLayout();
            Assert.AreEqual(second.Terminal.SessionId, model.FileBrowser.SessionId);
            Assert.IsEmpty(route.ReceivedCalls());

            model.Layout.CloseDocument(second);
            CheckLayout();
            Assert.AreSame(first.Terminal, model.ActiveTerminalTab);
            Assert.AreSame(browser, model.FileBrowser);
            var local = new TerminalDocument(new TerminalTabViewModel(new VelaTerminalControl())
            {
                LocalShell = new("pwsh", "PowerShell", "pwsh.exe"), ConnectionStatus = SessionStatus.Connected
            });
            model.Layout.AddDocument(local);
            CheckLayout();
            foreach (var (id, view) in views) Assert.AreEqual(id == "search", view.IsEnabled, id);
            model.Layout.CloseDocument(local);
            model.Layout.CloseDocument(first);
            CheckLayout();
            foreach (var (id, view) in views) Assert.IsFalse(view.IsEnabled, id);
            foreach (string id in SessionTools) tools.Close(id);
            Pump(window);
            var third = ToolTerminal("gamma.invalid");
            model.Layout.AddDocument(third);
            Pump(window);
            foreach (string id in SessionTools) Assert.IsFalse(tools.IsOpen(id), id);
        }
        finally { window.ForceClose(); }
    });

    [TestMethod]
    public Task SessionToolsRestoreOfflineAndOnlyExplicitTraceStartsProbes() => Session.RunOnUiAsync(async () =>
    {
        var store = Substitute.For<IAppDataStore>();
        var route = Substitute.For<ITraceRouteService>();
        var updates = Channel.CreateUnbounded<TraceUpdate>();
        CancellationToken traceToken = default;
        route.RunAsync(Arg.Any<TraceOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            traceToken = call.Arg<CancellationToken>();
            return updates.Reader.ReadAllAsync(traceToken);
        });
        var model = new MainWindowViewModel(sftpService: FileService(), traceRouteService: route, appDataStore: store);
        model.PrepareForStartup(new AppSettings { TerminalBehavior = new() { AutoOpenFileBrowser = false } });
        var window = new MainWindow { DataContext = model, Width = 1200, Height = 780 };
        ToolLayout saved;
        try
        {
            window.Show();
            Pump(window);
            var tools = window.Workbench!;
            Assert.IsFalse(tools.IsOpen("files"));
            model.Layout.AddDocument(ToolTerminal("sensitive.invalid"));
            Assert.IsFalse(tools.IsOpen("files"));
            foreach (string command in new[] { "tools.files", "tools.processes", "tools.monitor", "tools.trace", "search.terminal" })
                Assert.IsTrue(model.Commands.Execute(command));
            Pump(window);
            _ = route.Received(1).RunAsync(Arg.Is<TraceOptions>(o => o.Target == "sensitive.invalid"), Arg.Any<CancellationToken>());
            var search = (TerminalSearchView)tools.View("search")!;
            var input = search.GetVisualDescendants().OfType<TextBox>().Single();
            var count = search.FindControl<TextBlock>("SearchCount")!;
            var trace = (TraceRouteViewModel)tools.View("trace")!.DataContext!;
            updates.Writer.TryWrite(new([new TraceHop(1)], false, 1, null));
            ((VelaTerminalControl)model.ActiveTerminalTab!.TerminalEmulator).Feed("secret-query"u8.ToArray());
            input.Text = "secret-query";
            await WaitForUi(window, () => count.Text == "1/1" && trace.Hops.Count == 1);
            Assert.IsTrue(trace.IsRunning);
            tools.Factory.PinDockable(tools.Item("trace")!);
            tools.Factory.FloatDockable(tools.Item("monitor")!);
            Pump(window);
            model.Commands.Execute("layout.save");
            saved = tools.Capture();
            string json = JsonSerializer.Serialize(saved);
            Assert.IsFalse(json.Contains("sensitive.invalid") || json.Contains("secret-query"));
            model.ActiveTerminalTab.MarkDisconnected();
            Assert.IsTrue(traceToken.IsCancellationRequested);
            Assert.IsFalse(trace.IsRunning);
            Assert.IsEmpty(((TraceRouteViewModel)tools.View("trace")!.DataContext!).Hops);
            Assert.AreEqual(string.Empty, input.Text);
            Assert.AreEqual(string.Empty, count.Text);
            Assert.IsFalse(search.IsEnabled);
        }
        finally { window.ForceClose(); }

        store.GetAsync<ToolLayout>("windowLayout", "toolWorkspace.v1").Returns(saved);
        var next = new MainWindowViewModel(sftpService: FileService(), traceRouteService: route, appDataStore: store);
        next.PrepareForStartup(new AppSettings { TerminalBehavior = new() { AutoOpenFileBrowser = false } });
        window = new MainWindow { DataContext = next, Width = 1200, Height = 780 };
        try
        {
            window.Show();
            var tools = window.Workbench!;
            await WaitForUi(window, () => tools.IsOpen("search"));
            foreach (string id in SessionTools)
            {
                Assert.IsTrue(tools.IsOpen(id), id);
                Assert.IsFalse(tools.View(id)!.IsEnabled, id);
            }
            var restored = tools.Capture();
            Assert.AreEqual(saved.Pins.Single().Id, restored.Pins.Single().Id);
            Assert.AreEqual(saved.Windows.Count, restored.Windows.Count);
            Assert.AreEqual("search", ((IDock)tools.Item("files")!.Owner!).ActiveDockable!.Id);
            Assert.IsTrue(next.FileBrowser.IsVisible);
            next.Layout.AddDocument(ToolTerminal("another.invalid"));
            Pump(window);
            Assert.IsTrue(tools.View("files")!.IsEnabled);
            Assert.IsTrue(tools.View("search")!.IsEnabled);
            Assert.IsFalse(window.SearchHasFocus);
            _ = route.Received(1).RunAsync(Arg.Any<TraceOptions>(), Arg.Any<CancellationToken>());
            next.Commands.Execute("layout.reset");
            Assert.IsFalse(tools.IsOpen("files"));
            Assert.IsFalse(next.FileBrowser.IsVisible);
        }
        finally { window.ForceClose(); }
    });
}
