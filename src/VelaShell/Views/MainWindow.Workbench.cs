using ReactiveUI;
using ReactiveUI.Primitives.Signals;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Core;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Primitives;
using VelaShell.Controls;
using VelaShell.Core.Data;
using VelaShell.Core.Diagnostics;
using VelaShell.Core.Processes;
using VelaShell.Core.Resources;
using VelaShell.Core.Services;
using VelaShell.Docking;
using VelaShell.Infrastructure.Plugins;
using VelaShell.Presentation.Services;
using VelaShell.Services;
using VelaShell.ViewModels;

namespace VelaShell.Views;

public partial class MainWindow
{
    private ToolWorkspace? _tools;
    private MainWindowViewModel? _workbenchModel;
    private List<IDisposable>? _subscriptions;
    private TerminalTabView? _searchOwner;
    private bool _restored;
    private bool _syncing;

    private void InitializeWorkbench()
    {
        DisposeWorkbench();
        if (DataContext is not MainWindowViewModel vm) return;
        _workbenchModel = vm;
        DockHost.DataContext = vm;
        var services = (Application.Current as App)?.Services;
        var tools = _tools = new(ToolDockHost, DockHost, services?.GetService<IAppDataStore>());
        _subscriptions = new();
        vm.ToolRequested += RequestTool;
        vm.FileTransfer.ActivationRequested += ActivateTransfers;
        vm.WordColorsChanged += RefreshWordColors;
        vm.AiAssistant.Activated += ShowAssistant;
        vm.PropertyChanged += WorkbenchPropertyChanged;
        tools.Register("explorer", () => Strings.Get("Sidebar_Explorer"), () => new SidebarView { DataContext = vm.Sidebar }, Alignment.Left);
        tools.Register("quick", () => Strings.QuickCommands, () => new QuickCommandsView { DataContext = vm.Sidebar.QuickCommands, IsVisible = vm.Sidebar.QuickCommands is not null }, Alignment.Left);
        tools.Register("recent", () => Strings.RecentConnections, () =>
        {
            var recent = new RecentConnectionsView { DataContext = vm.Sidebar };
            recent.RecentConnectRequested += OnSidebarRecentConnectRequested;
            return recent;
        }, Alignment.Left);
        var files = new FileBrowserView { DataContext = vm.FileBrowser };
        files.EnableToolScrolling();
        tools.Register("files", () => Strings.Get("Cmd_SftpFileManager"), () => files, Alignment.Bottom,
            () => { if (!_syncing) vm.FileBrowser.IsVisible = false; });
        tools.Register("words", () => Strings.Get("Workbench_Words"), () => new WordColorsView(vm.CreateWordColors()));
        tools.Register("notifications", () => Strings.Notifications,
            () => new NotificationPanelView { DataContext = vm.NotificationPanel }, closed: () => vm.IsNotificationPanelOpen = false);
        tools.Register("tunnel", () => Strings.Get("Tunnel_Title"), () =>
        {
            if (!vm.IsTunnelPanelOpen) vm.OpenTunnelPanel();
            return new TunnelPanelView { DataContext = vm.TunnelPanel };
        }, closed: () => vm.IsTunnelPanelOpen = false);
        tools.Register("xserver", () => Strings.Get("XServer_PanelTitle"), () => new XServerPanelView { DataContext = vm.XServer },
            closed: () => vm.XServer.IsPanelOpen = false, persistent: false);
        tools.Register("ai", () => string.IsNullOrWhiteSpace(vm.AiAssistant.Title) ? Strings.Get("Menu_AiAssistantTip") : vm.AiAssistant.Title, () => new ReparentingHost { Target = vm.AiAssistant.Content },
            closed: vm.AiAssistant.Hide, persistent: false);
        tools.Register("transfers", () => Strings.Get("Transfer_Title"), () => new FileTransferView { DataContext = vm.FileTransfer },
            Alignment.Bottom, () => vm.FileTransfer.IsPanelVisible = false);
        tools.Register("palette", () => Strings.Get("Cmd_CommandPalette"), () => new CommandPaletteView { DataContext = vm.CommandPalette },
            Alignment.Bottom, vm.CommandPalette.Close, persistent: false);
        tools.Register("channels", () => Strings.Get("ChannelManager_Title"), () => new ChannelManagerWindow { DataContext = new ChannelManagerViewModel(vm) },
            Alignment.Bottom);
        tools.Register("history", () => Strings.Get("Cmd_CommandHistory"), () =>
        {
            var tree = vm.Sidebar.SessionTree;
            var model = new CommandHistoryViewModel(vm.GlobalCommandHistory, () => vm.ActiveCommandOrigin,
                vm.InsertIntoActiveTerminal, () => tree?.LoadedSessions ?? []);
            var view = new CommandHistoryWindow { DataContext = model };
            if (tree is not null)
            {
                tree.StructureChanged += model.Refresh;
                view.Closed += (_, _) => tree.StructureChanged -= model.Refresh;
            }
            return view;
        }, Alignment.Bottom);
        if (services?.GetService<PluginManager>() is { } manager)
            tools.Register("plugins", () => Strings.Get("PluginManager_Title"), () => new PluginManagerWindow
            {
                DataContext = new PluginManagerViewModel(manager, services.GetService<PluginPermissionGate>(),
                    services.GetService<Infrastructure.Plugins.Market.IPluginMarketClient>(), services.GetService<PluginNotificationService>())
            }, Alignment.Bottom);

        tools.Apply(ToolWorkspace.Default(vm.FileBrowser.IsVisible));
        BuildMenu(vm);
        void Track(string id, IObservable<bool> state)
        {
            _subscriptions.Add(state.Subscribe(visible => RunOnUiThread(() =>
            {
                if (_syncing || _tools != tools || vm.IsLockScreenVisible) return;
                if (visible)
                {
                    // 恢复布局时保留用户上次选中的标签。
                    if (!tools.IsOpen(id) || id != "transfers") tools.Show(id);
                }
                else if (tools.IsOpen(id))
                {
                    _syncing = true;
                    try { tools.Close(id); }
                    finally { _syncing = false; }
                }
            })));
        }
        _subscriptions.Add(vm.WhenAnyValue(x => x.FileBrowser).Subscribe(browser => files.DataContext = browser));
        Track("files", vm.WhenAnyValue(x => x.FileBrowser.IsVisible));
        Track("tunnel", vm.WhenAnyValue(x => x.IsTunnelPanelOpen));
        Track("xserver", vm.WhenAnyValue(x => x.XServer.IsPanelOpen));
        Track("notifications", vm.WhenAnyValue(x => x.IsNotificationPanelOpen));
        Track("ai", vm.WhenAnyValue(x => x.AiAssistant.IsVisible));
        Track("transfers", vm.WhenAnyValue(x => x.FileTransfer.IsPanelVisible));
        Track("palette", vm.WhenAnyValue(x => x.CommandPalette.IsOpen));
        if (_openedInitialized) RestoreWorkbench();
    }

    private void RestoreWorkbench()
    {
        if (_restored || _workbenchModel is not { IsLockScreenVisible: false } vm || _tools is not { } tools) return;
        _restored = true;
        FireAndForget.Run(async () =>
        {
            await tools.RestoreAsync(() => !vm.IsLockScreenVisible);
            if (vm.IsLockScreenVisible) { _restored = false; return; }
            if (_tools != tools) return;
            if (!vm.FileBrowser.IsVisible) tools.Close("files");
            if (tools.IsOpen("notifications")) vm.IsNotificationPanelOpen = true;
            if (tools.IsOpen("transfers")) vm.FileTransfer.IsPanelVisible = true;
        });
    }

    private void WorkbenchPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.WindowTitle) && _workbenchModel is { } vm)
            BuildMenu(vm);
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveTerminalTab))
        {
            if (_searchOwner is not null) _tools?.Close("search");
            if (_tools?.View("history")?.DataContext is CommandHistoryViewModel history) history.Refresh();
        }
        if (e.PropertyName == nameof(MainWindowViewModel.NotificationPanel) && _tools?.View("notifications") is { } panel)
            panel.DataContext = _workbenchModel?.NotificationPanel;
    }

    private void DisposeWorkbench()
    {
        if (_workbenchModel is { } vm)
        {
            vm.ToolRequested -= RequestTool;
            vm.FileTransfer.ActivationRequested -= ActivateTransfers;
            vm.WordColorsChanged -= RefreshWordColors;
            vm.AiAssistant.Activated -= ShowAssistant;
            vm.PropertyChanged -= WorkbenchPropertyChanged;
        }
        foreach (var sub in _subscriptions ?? []) sub.Dispose();
        _tools?.Dispose();
        _tools = null;
        _workbenchModel = null;
        _restored = false;
    }

    private void ActivateTransfers() => RunOnUiThread(() => RequestTool("transfers"));

    private void RefreshWordColors() => RunOnUiThread(() =>
    {
        if (_tools?.View("words") is WordColorsView colors) colors.Refresh();
    });

    private void ShowAssistant() => RequestTool("ai");

    private void RequestTool(string id)
    {
        if (_tools is not { } tools || _workbenchModel is not { IsLockScreenVisible: false } vm) return;
        switch (id)
        {
            case "save":
                tools.SaveNow();
                break;
            case "reset":
                tools.Reset(vm.FileBrowser.IsVisible);
                break;
            case "explorer" when tools.IsOpen(id):
                tools.Close(id);
                break;
            case "notifications":
                vm.IsNotificationPanelOpen = true;
                tools.Show(id);
                break;
            case "group":
                FireAndForget.Run(async () =>
                {
                    if (vm.Sidebar.SessionTree is not { } tree) return;
                    string? name = await MessageDialog.PromptAsync(this, Strings.Get("Tree_GroupNamePrompt"), string.Empty);
                    await tree.CreateGroupAsync(name);
                });
                break;
            case "import":
                _ = OpenSessionImportDialogAsync();
                break;
            default:
                tools.Show(id);
                break;
        }
    }

    internal void OpenChannelManager() => RequestTool("channels");
    private void OpenPluginManager() => RequestTool("plugins");

    private void ShowProcesses(Guid sessionId, string label)
    {
        if ((Application.Current as App)?.Services?.GetService<IRemoteProcessService>() is not { } service) return;
        ShowSessionTool($"processes.{sessionId}", Strings.Get("Cmd_ProcessManager"),
            () => new ProcessManagerView { DataContext = new ProcessManagerViewModel(service, sessionId, label) });
    }

    private void ShowMonitor(Guid sessionId, string label)
    {
        if ((Application.Current as App)?.Services?.GetService<ISessionMetricsService>() is not { } service) return;
        ShowSessionTool($"monitor.{sessionId}", Strings.Get("Monitor_Title"),
            () => new ResourceMonitorWindow { DataContext = new ResourceMonitorWindowViewModel(service, sessionId, label) });
    }

    private void ShowTrace(MainWindowViewModel vm, string host, string label) =>
        ShowSessionTool($"trace.{host.ToUpperInvariant()}", Strings.Get("Trace_Title"), () =>
        {
            var services = (Application.Current as App)?.Services;
            var settings = services?.GetService<ISettingsService>();
            var model = new TraceRouteViewModel(vm.TraceRouteService, services?.GetService<IIpGeolocationService>(),
                path => _ = RememberGeoDatabaseAsync(settings, path));
            model.PointAt(host, label);
            return new TraceRouteWindow { DataContext = model };
        });

    private void ShowSessionTool(string id, string title, Func<Control> create)
    {
        if (_tools is not { } tools) return;
        tools.Register(id, () => title, create, Alignment.Bottom, persistent: false);
        tools.Show(id);
    }

    private void OnTerminalSearchRequested(object? sender, EventArgs e)
    {
        var view = DockHost.GetVisualDescendants().OfType<TerminalTabView>()
            .FirstOrDefault(v => v.IsEffectivelyVisible && v.DataContext == _workbenchModel?.ActiveTerminalTab);
        view?.OpenSearch();
    }

    internal void ShowSearch(TerminalTabView view, Control bar)
    {
        if (_tools is not { } tools) return;
        if (_searchOwner != view)
        {
            tools.Close("search");
            _searchOwner = view;
            if (bar.Parent is Panel panel) panel.Children.Remove(bar);
            tools.Register("search", () => Strings.Get("Cmd_FindInTerminal"), () => bar, Alignment.Bottom, () =>
            {
                _searchOwner = null;
                view.EndSearch();
            }, persistent: false);
        }
        tools.Show("search");
    }

    internal void HideSearch() => _tools?.Close("search");

    private void BuildMenu(MainWindowViewModel vm)
    {
        ToolWorkspace.LocalizeDock();
        _tools?.RefreshTitles();
        RefreshWordColors();
        Menu menu = TitleBarHost.MainMenu;
        menu.Items.Clear();
        void Category(string title, params string[] ids)
        {
            var parent = new MenuItem { Header = title };
            menu.Items.Add(parent);
            void Populate()
            {
                parent.Items.Clear();
                foreach (string id in ids)
                {
                    if (id == "-") { parent.Items.Add(new Separator()); continue; }
                    if (id == "local")
                    {
                        foreach (var shell in vm.Commands.All.Where(c => c.Id.StartsWith("local.", StringComparison.Ordinal)))
                            Add(shell.Id);
                    }
                    else Add(id);
                }
            }
            void Add(string id)
            {
                var tree = vm.Sidebar.SessionTree;
                (string? label, ICommand? command) = id switch
                {
                    "tree.open" => (Strings.Get("Tree_ImportFile"), tree?.ImportFileCommand),
                    "tree.save" => (Strings.Get("Tree_ExportAll"), tree?.ExportAllCommand),
                    "tree.csv" => (Strings.Get("Tree_SaveCsvTemplate"), tree?.SaveCsvTemplateCommand),
                    "tree.sort" => (Strings.Get("Tree_SortGroupsByName"), tree?.SortGroupsByNameCommand),
                    "tree.collapse" => (Strings.Get("Tree_CollapseAll"), tree?.CollapseAllCommand),
                    "tree.expand" => (Strings.Get("Tree_ExpandAll"), tree?.ExpandAllCommand),
                    "tools.xserver" when vm.XServer.IsSupported => (Strings.Get("XServer_PanelTitle"), vm.XServer.ButtonCommand),
                    _ => (null, null)
                };
                var action = vm.Commands.Find(id);
                if (action is null && label is null && id != "velashell.ai.chat") return;
                var item = new MenuItem
                {
                    Header = label ?? action?.Title ?? Strings.Get("Menu_AiAssistantTip"),
                    Command = command,
                    IsEnabled = command is not null || action?.IsEnabled == true
                };
                var hint = (_keymapService?.Current ?? ShortcutKeymap.Default).HintFor(id, action?.Shortcut);
                if (!string.IsNullOrWhiteSpace(hint) && ShortcutGestures.TryParse(hint, out var gesture))
                    item.InputGesture = gesture;
                string tool = id switch
                {
                    "view.sidebar" => "explorer", "app.palette" => "palette", "velashell.ai.chat" => "ai",
                    "tools.processes" => $"processes.{vm.ActiveTerminalTab?.SessionId}",
                    "tools.monitor" => $"monitor.{vm.ActiveTerminalTab?.SessionId}",
                    "tools.trace" => $"trace.{vm.ActiveTerminalTab?.Profile?.Host.ToUpperInvariant()}",
                    "search.terminal" => "search", _ => id[(id.LastIndexOf('.') + 1)..]
                };
                if (command is null)
                    item.Click += (_, _) =>
                    {
                        // 菜单再点已显示的工具即收起。后台标签先选中，命令面板仍只负责打开。
                        if (id is "tools.words" or "tools.processes" or "tools.monitor" or "tools.trace"
                            && _tools?.View(tool) is { IsEffectivelyVisible: true } view && TopLevel.GetTopLevel(view) is not null)
                            _tools.Close(tool);
                        else vm.Commands.Execute(id);
                    };
                if (_tools?.IsOpen(tool) == true)
                    item.Icon = new TextBlock { Text = "\u2713" };
                parent.Items.Add(item);
            }
            Populate();
            parent.SubmenuOpened += (_, _) => Populate();
        }
        Category(Strings.Get("Workbench_Session"), "session.new", "session.group", "local", "-", "session.clone",
            "session.reconnect", "session.close", "session.close.all", "-", "tree.open", "tree.save", "tree.csv", "session.import");
        Category(Strings.Get("Workbench_Edit"), "edit.copy", "edit.paste", "edit.clear", "search.terminal", "app.palette");
        Category(Strings.Get("Workbench_View"), "view.sidebar", "view.quick", "view.recent", "tools.files", "tools.transfers",
            "view.notifications", "-", "tree.sort", "tree.expand", "tree.collapse", "-", "view.zoom.in", "view.zoom.out", "view.zoom.reset");
        Category(Strings.Get("Workbench_Terminal"), "tools.history", "tools.channels", "terminal.fillSharedPassword", "session.break",
            "terminal.linegutter", "terminal.export");
        Category(Strings.Get("Workbench_Tools"), "tools.words", "tools.tunnel", "tools.processes", "tools.monitor", "tools.trace",
            "tools.connectionInfo", "tools.diagnostics", "tools.healthCheck", "tools.xserver", "-", "app.settings");
        Category(Strings.Plugins, "tools.plugins", "velashell.ai.chat");
        Category(Strings.Get("Workbench_Window"), "split.horizontal", "split.vertical", "pane.maximize", "pane.equalize", "-",
            "layout.save", "layout.reset");
        Category(Strings.Get("Workbench_Help"), "app.logs.open", "app.settings.about");
    }
}
