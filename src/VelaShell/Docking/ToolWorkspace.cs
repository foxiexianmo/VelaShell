using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using Microsoft.Extensions.Logging;
using VelaShell.Controls;
using VelaShell.Controls.Controls;
using VelaShell.Core.Data;
using VelaShell.Core.Logging;
using VelaShell.Views;
using VelaShell.Core.Resources;
using Orientation = Dock.Model.Core.Orientation;

namespace VelaShell.Docking;

/// <summary>仅存工具标识与几何。内容、连接信息、终端文档和命令均不序列化。</summary>
internal sealed record ToolLayout
{
    public string Kind { get; init; } = "group";
    public double? Size { get; init; }
    public Alignment Edge { get; init; }
    public string? Active { get; init; }
    public List<string> Tabs { get; init; } = [];
    public List<ToolLayout> Children { get; init; } = [];
    public List<ToolFloat> Windows { get; set; } = [];
    public Dictionary<string, ToolPosition> Positions { get; set; } = [];
    public Dictionary<string, ToolHome> Homes { get; set; } = [];
    public List<ToolPin> Pins { get; set; } = [];
}

internal sealed record ToolPosition(Alignment Edge, double? Size, string? Peer, bool AutoHide, ToolBounds? Frame);
internal sealed record ToolBounds(double X, double Y, double Width, double Height);
internal sealed record ToolPin(string Id, Alignment Edge, double? Width, double? Height);
internal sealed record ToolFloat(ToolLayout Layout, double X, double Y, double Width, double Height);

/// <summary>外层只管理工具。唯一的文档区始终指向同一 VelaDock 实例。</summary>
internal sealed partial class ToolWorkspace : IDisposable
{
    private const string Collection = "windowLayout";
    private const string LayoutKey = "toolWorkspace.v1";
    private static readonly ILogger Log = AppLog.For("ToolWorkspace");
    private readonly Factory _factory;
    private readonly DockControl _host;
    private readonly IAppDataStore? _store;
    private readonly Control _documents;
    private readonly Dictionary<string, Entry> _entries = [];
    private readonly Dictionary<string, Pane> _open = [];
    private readonly Dictionary<string, DockToolView> _background = [];
    private Dictionary<string, ToolPosition> _positions = [];
    private bool _canSave;
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private Task _writing = Task.CompletedTask;
    private bool _changing;
    private bool _disposed;
    private int _revision;
    private IDocumentDock _center = null!;
    private IRootDock _root = null!;

    private sealed record Entry(Func<string> Title, Func<Control> Create, Alignment Edge, Action? Closed, bool Persistent,
        Action<Control>? BindSession);
    private sealed class Pane(Control content) : Tool
    {
        public Control View { get; } = content;
    }

    private sealed class WorkspaceDocument(Control content) : Document
    {
        public Control View { get; } = content;
    }

    internal ToolWorkspace(DockControl host, Control documents, IAppDataStore? store)
    {
        _factory = new ToolFactory(this);
        _host = host;
        _documents = documents;
        _store = store;
        _canSave = store is null;
        RegisterTemplates(host);
        _factory.DefaultHostWindowLocator = () =>
        {
            var window = new ToolWindow(this);
            // 拖出时保持原窗口的指针捕获，直到本次手势结束。
            if (OperatingSystem.IsWindows())
            {
                if (_drag?.Detaching == true) window.ShowActivated = false;
                window.ToolChromeControlsWholeWindow = false;
                window.WindowDecorations = WindowDecorations.BorderOnly;
                window.ExtendClientAreaToDecorationsHint = true;
            }
            RegisterTemplates(window);
            window.PositionChanged += (_, _) => Changed();
            window.SizeChanged += (_, _) => Changed();
            return window;
        };
        _factory.DockableClosed += (_, e) =>
        {
            if (e.Dockable is Pane pane && !_changing)
                Forget(pane);
        };
        _factory.WindowRemoved += (_, _) => Dispatcher.UIThread.Post(ReconcileWindows);
        _factory.DockableAdded += (_, _) => Changed();
        _factory.DockableRemoved += (_, _) => Changed();
        _factory.DockablePinned += (_, _) => Changed();
        _factory.DockableUnpinned += (_, _) => Changed();
        _factory.ActiveDockableChanged += (_, _) => Changed();
        _factory.DockableInit += (_, e) =>
        {
            if (e.Dockable is INotifyPropertyChanged model)
            {
                model.PropertyChanged -= GeometryChanged;
                model.PropertyChanged += GeometryChanged;
            }
        };
        _save.Tick += (_, _) => Flush();
    }

    static ToolWorkspace()
    {
        // Dock 默认让标题占满余宽，点阵只剩 12 px。标题按需取宽，余宽留给拖动手柄。
        Control.LoadedEvent.AddClassHandler<ToolChromeControl>(static (chrome, _) =>
        {
            if (chrome.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Name == "PART_Grid")
                is not { Parent: Grid header } || header.ColumnDefinitions.Count != 3) return;
            if (TopLevel.GetTopLevel(chrome) is ToolWindow window &&
                header.Children.OfType<StackPanel>().FirstOrDefault() is { } actions &&
                !actions.Children.Any(c => c.Name == "RestoreDockButton"))
            {
                var icon = new LucideIcon { Width = 15, Height = 15 };
                icon.Bind(LucideIcon.DataProperty, new DynamicResourceExtension("Icon.restore-dock"));
                icon.Bind(LucideIcon.ForegroundProperty, new DynamicResourceExtension("VelaTextPrimary"));
                var button = new Button { Name = "RestoreDockButton", Content = icon, Width = 20, Height = 20 };
                button.Bind(Button.ThemeProperty, new DynamicResourceExtension("VelaTitleActionButtonTheme"));
                button.Bind(ToolTip.TipProperty, new DynamicResourceExtension("WorkbenchRestoreDockString"));
                button.Bind(AutomationProperties.NameProperty, new DynamicResourceExtension("WorkbenchRestoreDockString"));
                button.Click += (_, _) => window.RestoreTools();
                actions.Children.Insert(0, button);
            }
            if (header.ColumnDefinitions[0].Width.IsAuto) return;
            if (header.Parent is Grid grip)
                grip.Bind(Panel.BackgroundProperty, new DynamicResourceExtension("VelaBgSidebar"));
            foreach (var path in header.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>())
                path.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new DynamicResourceExtension("VelaTextPrimary"));
            header.ColumnDefinitions[0].Width = GridLength.Auto;
            header.ColumnDefinitions[1].Width = new(1, GridUnitType.Star);
            if (header.Children.OfType<Panel>().FirstOrDefault() is { } title)
            {
                var buttons = header.Children.OfType<StackPanel>().FirstOrDefault();
                void ConstrainTitle() => title.MaxWidth = Math.Max(0, header.Bounds.Width - (buttons?.Bounds.Width ?? 60) - 22);
                if (buttons is not null) buttons.SizeChanged += (_, _) => ConstrainTitle();
                header.SizeChanged += (_, _) => ConstrainTitle();
                ConstrainTitle();
            }
        });
    }

    internal static void LocalizeDock()
    {
        if (Application.Current is not { } app) return;
        app.Resources["WorkbenchRestoreDockString"] = Strings.Get("Workbench_RestoreDock");
        foreach (var prefix in new[] { "ToolChromeControl", "ToolTabStripItem" })
        {
            app.Resources[prefix + "FloatString"] = Strings.Get("Workbench_Float");
            app.Resources[prefix + "DockString"] = Strings.Get("Workbench_Dock");
            app.Resources[prefix + "AutoHideString"] = Strings.Get("Workbench_AutoHide");
            app.Resources[prefix + "CloseString"] = Strings.Get("Close");
        }
    }

    private void RegisterTemplates(Control host)
    {
        // 模板也参与后代控件的查找。欢迎页清空、文件行回收时内容为 null，
        // Avalonia 的引用类型模板会匹配它，必须把匹配范围限定为实际的停靠项。
        host.DataTemplates.Add(new FuncDataTemplate(
            static item => item is WorkspaceDocument or Pane,
            static (item, _) => item switch
            {
                WorkspaceDocument document => new ReparentingHost { Target = document.View },
                Pane pane => new ToolPaneScrollViewer(pane.Id, pane.View),
                _ => null
            }));
        host.AddHandler(InputElement.PointerPressedEvent, GripPressed, RoutingStrategies.Tunnel);
    }

    private void GripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control host || e.Source is not Control source || !e.GetCurrentPoint(source).Properties.IsLeftButtonPressed)
            return;
        _drag?.End(cancel: true);
        // 终端正文、文件列表等区域也会经过这个入口。只认工具栏里的拖柄或实际标签。
        bool grip = false;
        foreach (var node in source.GetSelfAndVisualAncestors())
        {
            if (node == host || node is Button) return;
            if (node is ToolTabStripItem { DataContext: Pane { Owner: IToolDock group } tab })
            {
                if (e.ClickCount == 1 && TopLevel.GetTopLevel(host) is Window owner)
                    _drag = new ToolDrag(this, owner, e, group, tab, node.FindAncestorOfType<ToolTabStrip>());
                return;
            }
            if (node is Grid { Name: "PART_Grip" }) grip = true;
            if (!grip || node is not ToolChromeControl { DataContext: IToolDock { ActiveDockable: Pane pane } dock })
                continue;
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_disposed || Item(pane.Id) != pane) return;
                    if (host is ToolWindow floating)
                    {
                        floating.WindowState = floating.WindowState == WindowState.Maximized
                            ? WindowState.Normal : WindowState.Maximized;
                    }
                    else if (_factory.FindRoot(dock, _ => true) == _root)
                        _factory.FloatDockable(pane);
                });
            }
            else if (OperatingSystem.IsWindows() && e.ClickCount == 1 && TopLevel.GetTopLevel(host) is Window window
                && window is not ToolWindow { WindowState: not WindowState.Normal } && dock != _root.PinnedDock)
                _drag = new ToolDrag(this, window, e, dock, null, null);
            return;
        }
    }

    private void GeometryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IDockable.Proportion) or nameof(IDockable.PinnedBounds))
            Changed();
    }

    public void Register(string id, Func<string> title, Func<Control> create, Alignment edge = Alignment.Right,
        Action? closed = null, bool persistent = true, Action<Control>? bindSession = null) =>
        _entries[id] = new(title, create, edge, closed, persistent, bindSession);

    // 只替换模型，不调用 Show / Close，也不激活后台标签、预览图钉或移动浮窗。
    internal void RebindSession()
    {
        foreach (var (id, entry) in _entries)
        {
            if (entry.BindSession is not { } bind) continue;
            // 复位时暂存的采样任务只能在原会话内继续。
            if (_background.Remove(id, out var hidden)) hidden.CloseTool();
            if (!_open.TryGetValue(id, out var pane)) continue;
            (pane.View.DataContext as IDisposable)?.Dispose();
            bind(pane.View);
            pane.Title = (pane.View as DockToolView)?.Title ?? entry.Title();
        }
    }

    public void RefreshTitles()
    {
        foreach (var (id, pane) in _open)
            if (pane.View is not DockToolView { Title: not null })
                pane.Title = _entries[id].Title();
    }

    public bool IsOpen(string id) => _open.ContainsKey(id);
    public Control? View(string id) => _open.GetValueOrDefault(id)?.View;
    internal Factory Factory => _factory;
    internal IRootDock Root => _root;
    internal IDockable? Item(string id) => _open.GetValueOrDefault(id);

    private Pane OpenPane(string id)
    {
        if (_open.TryGetValue(id, out Pane? existing)) return existing;
        Entry entry = _entries[id];
        bool resumed = _background.Remove(id, out var previous);
        Control view = previous ?? entry.Create();
        if (!resumed) entry.BindSession?.Invoke(view);
        var pane = new Pane(view)
        {
            Id = id, Title = (view as DockToolView)?.Title ?? entry.Title(),
            CanDockAsDocument = false, CanPin = true, CanClose = true, CanFloat = true
        };
        _open.Add(id, pane);
        if (!resumed && view is DockToolView tool)
        {
            tool.CloseRequested += () => Close(id);
            tool.OpenTool();
        }
        return pane;
    }

    private void Forget(Pane pane, bool resetting = false)
    {
        if (!_open.Remove(pane.Id)) return;
        if (pane.View is DockToolView tool)
        {
            // 复位仅改变布局。监视和跟踪任务在重新打开时继续使用原视图。
            if (resetting && (pane.Id.Contains('.') || pane.Id is "plugins" or "monitor" or "processes" or "trace"))
            {
                _background[pane.Id] = tool;
                return;
            }
            tool.CloseTool();
        }
        Entry entry = _entries[pane.Id];
        if (!entry.Persistent && (pane.Id.Contains('.') || pane.Id == "search")) _entries.Remove(pane.Id);
        entry.Closed?.Invoke();
        Changed();
    }

    private void ReconcileWindows()
    {
        if (_disposed || _changing || _root is null) return;
        foreach (Pane pane in _open.Values.ToArray())
        {
            var root = _factory.FindRoot(pane, _ => true);
            if (root != _root && _root.Windows?.Any(w => w.Layout == root) != true && !_factory.IsDockablePinned(pane, _root))
                Forget(pane);
        }
        Changed();
    }

    public void Show(string id)
    {
        if (_changing || _disposed || !_entries.ContainsKey(id)) return;
        if (!_open.TryGetValue(id, out Pane? pane))
        {
            pane = OpenPane(id);
            // 新传输页跟随文件管理器的实际标签组（包括浮窗），不按方位猜测同侧的其他组。
            if (id == "transfers" && Item("files") is { Owner: IToolDock group } files
                && group.VisibleDockables?.Contains(files) == true && !_factory.IsDockablePinned(files, _root))
            {
                _factory.AddDockable(group, pane);
            }
            else if (_positions.TryGetValue(PositionKey(id), out var saved))
            {
                Place(pane, saved);
                if (saved.Frame is { } frame && pane.Owner is IDock owner)
                {
                    var position = OnScreen(frame.X, frame.Y);
                    // Place 只在重建浮窗前临时挂载，不能覆盖真正的停靠位置。
                    _changing = true;
                    try
                    {
                        _factory.SplitToWindow(owner, pane, position.X, position.Y,
                            Math.Clamp(frame.Width, 200, 8192), Math.Clamp(frame.Height, 100, 8192));
                    }
                    finally { _changing = false; }
                }
                else if (saved.AutoHide)
                    _factory.PinDockable(pane);
            }
            else Place(pane);
        }
        else if (id == "transfers" && pane.View.IsEffectivelyVisible
            && TopLevel.GetTopLevel(pane.View) is Window { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            return;
        }
        if (_factory.IsDockablePinned(pane, _root))
            _factory.PreviewPinnedDockable(pane);
        else
        {
            _factory.SetActiveDockable(pane);
            if (_factory.FindRoot(pane, _ => true) is { Window: { } window } root && root != _root)
                window.SetActive();
        }
        Changed();
    }

    // 只保留工具类型，动态窗口的主机名和会话 ID 不写入布局。
    private static string PositionKey(string id) => id.Split('.')[0];

    private void RememberPosition(Pane pane)
    {
        var key = PositionKey(pane.Id);
        if (key != "files" && _entries[pane.Id] is { Persistent: true, BindSession: null }) return;
        bool pinned = _factory.IsDockablePinned(pane, _root);
        Alignment edge = _entries[pane.Id].Edge;
        var dock = pane.Owner as IToolDock;
        if (pinned)
        {
            foreach (var side in new[] { Alignment.Top, Alignment.Left, Alignment.Bottom, Alignment.Right })
                if (Pinned(_root, side)?.Contains(pane) == true) edge = side;
        }
        else if (dock is not null) edge = dock.Alignment;
        var peer = dock?.VisibleDockables?.FirstOrDefault(item => item != pane && Persistent(item))?.Id;
        ToolBounds? frame = null;
        if (_factory.FindRoot(pane, _ => true) is { Window: { } window } root && root != _root)
        {
            window.Save();
            frame = new(Finite(window.X) ?? 0, Finite(window.Y) ?? 0, Finite(window.Width) ?? 600, Finite(window.Height) ?? 400);
        }
        _positions[key] = new(edge, Finite(dock?.Proportion ?? double.NaN), peer, pinned, frame);
    }

    private void Place(Pane pane, ToolPosition? saved = null)
    {
        if (saved?.Peer is { } id && DockedGroup(id) is { } peer)
        {
            _factory.AddDockable(peer, pane);
            return;
        }
        Alignment side = saved?.Edge ?? _entries[pane.Id].Edge;
        var group = Walk(_root).OfType<IToolDock>().FirstOrDefault(d => d.Alignment == side &&
            (side != Alignment.Left || d.VisibleDockables?.Any(t => t.Id == "explorer") == (pane.Id == "explorer")));
        if (group is not null)
        {
            _factory.AddDockable(group, pane);
            return;
        }
        IDock anchor = _center;
        if (side is Alignment.Left or Alignment.Right)
        {
            while (anchor.Owner is IProportionalDock { Orientation: Orientation.Vertical } parent)
                anchor = parent;
        }
        var fraction = side switch
        {
            Alignment.Left => .23, Alignment.Right => .32, _ => pane.Id == "search" ? .15 : .38
        };
        if (saved?.Size is > .05 and < .9) fraction = saved.Size.Value;
        SplitBeside(pane, anchor, side, side, fraction);
    }

    private void SplitBeside(Pane pane, IDock anchor, Alignment side, Alignment edge, double fraction)
    {
        var group = new ToolDock
        {
            Alignment = edge, VisibleDockables = _factory.CreateList<IDockable>(pane), ActiveDockable = pane
        };
        _factory.SplitToDock(anchor, group, side switch
        {
            Alignment.Left => DockOperation.Left, Alignment.Bottom => DockOperation.Bottom,
            Alignment.Top => DockOperation.Top, _ => DockOperation.Right
        });
        // SplitToDock 默认平分目标。保留旁边工具组的宽度，只从目标区划出新工具的空间。
        double total = double.IsFinite(anchor.Proportion) && double.IsFinite(group.Proportion)
            ? Math.Min(1, anchor.Proportion + group.Proportion) : 1;
        anchor.Proportion = anchor.CollapsedProportion = total * (1 - fraction);
        group.Proportion = group.CollapsedProportion = total * fraction;
    }

    public void Close(string id)
    {
        if (_changing || !_open.TryGetValue(id, out Pane? pane)) return;
        RememberPosition(pane);
        _factory.CloseDockable(pane);
    }

    private static IEnumerable<IDockable> Walk(IDockable item)
    {
        yield return item;
        if (item is not IDock { VisibleDockables: { } children }) yield break;
        foreach (var child in children)
            foreach (var node in Walk(child)) yield return node;
    }

    internal static ToolLayout Default(bool files) => new()
    {
        Kind = "horizontal",
        Children =
        [
            new() { Size = .21, Kind = "vertical", Children =
            [
                new() { Size = .64, Edge = Alignment.Left, Tabs = ["explorer"] },
                new() { Size = .36, Edge = Alignment.Left, Tabs = ["quick", "recent"] }
            ] },
            new() { Size = .79, Kind = "vertical", Children =
            [
                new() { Kind = "center", Size = files ? .62 : 1 },
                new() { Size = .38, Edge = Alignment.Bottom, Tabs = files ? ["files"] : [] }
            ] }
        ]
    };

    public async Task RestoreAsync(Func<bool>? mayRestore = null)
    {
        if (_store is null) return;
        int revision = _revision;
        _save.Stop();
        try
        {
            var saved = await _store.GetAsync<ToolLayout>(Collection, LayoutKey);
            if (saved is not null && !_disposed && revision == _revision && mayRestore?.Invoke() != false)
                Apply(saved);
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Could not restore tool windows");
            if (!_disposed && _root is null) Apply(Default(false));
        }
        finally
        {
            _canSave = !_disposed && mayRestore?.Invoke() != false;
            if (_canSave && revision != _revision) Changed();
        }
    }

    public void Reset(bool files)
    {
        Apply(Default(files), resetting: true);
        SaveNow();
    }

    public void SaveNow()
    {
        // 用户明确保存的布局优先于启动时仍在读取的快照。
        _revision++;
        _canSave = true;
        Flush();
    }

    private PixelPoint OnScreen(double x, double y)
    {
        var position = new PixelPoint((int)x, (int)y);
        return TopLevel.GetTopLevel(_host) is Window owner && owner.Screens.ScreenFromPoint(position) is null
            ? new PixelPoint(owner.Position.X + 40, owner.Position.Y + 40) : position;
    }

    private static int Validate(ToolLayout layout)
    {
        if (layout is not { Tabs: not null, Children: not null, Windows: not null, Pins: not null, Positions: not null }
            || layout.Tabs.Any(string.IsNullOrEmpty) || layout.Pins.Any(pin => string.IsNullOrEmpty(pin?.Id))
            || layout.Positions.Values.Any(value => value is null)
            || layout.Homes?.Values.Any(home => home?.Tabs is null || home.Tabs.Any(string.IsNullOrEmpty)
                || home.Neighbors is null || home.Neighbors.Any(n => n?.Anchors is null || n.Anchors.Any(string.IsNullOrEmpty))) == true)
            throw new InvalidDataException("Invalid tool layout");
        foreach (var frame in layout.Windows)
            if (Validate(frame.Layout) != 0) throw new InvalidDataException("Floating document area");
        return layout.Kind switch
        {
            "center" => 1,
            "group" => 0,
            "horizontal" or "vertical" => layout.Children.Sum(Validate),
            _ => throw new InvalidDataException("Unknown dock type")
        };
    }

    internal void Apply(ToolLayout layout, bool resetting = false)
    {
        _drag?.End(cancel: true);
        _changing = true;
        try
        {
            if (Validate(layout) != 1) throw new InvalidDataException("Invalid document count");
            var used = new HashSet<string>();
            var root = BuildRoot(layout, used);
            if (root is null || Walk(root).OfType<IDocumentDock>().SingleOrDefault() is not { } center)
                throw new InvalidDataException("Missing document area");
            foreach (var frame in layout.Windows)
            {
                var floating = BuildRoot(frame.Layout, used);
                if (floating is null || Walk(floating).Any(x => x is IDocumentDock)) continue;
                var window = _factory.CreateDockWindow();
                window.Id = nameof(IDockWindow);
                window.Layout = floating;
                floating.Window = window;
                window.Width = Math.Clamp(frame.Width, 200, 8192);
                window.Height = Math.Clamp(frame.Height, 100, 8192);
                var position = OnScreen(frame.X, frame.Y);
                window.X = position.X;
                window.Y = position.Y;
                root.Windows ??= _factory.CreateList<IDockWindow>();
                root.Windows.Add(window);
            }
            _root?.ExitWindows.Execute(null);
            _host.Layout = null;
            _root = root;
            _center = center;
            _factory.InitLayout(root);
            _host.Layout = root;
            _positions = new(layout.Positions);
            _homes = layout.Homes is null ? [] : new(layout.Homes);
            foreach (var old in _open.Values.Where(p => !used.Contains(p.Id)).ToArray()) Forget(old, resetting);
        }
        finally { _changing = false; }
    }

    private IRootDock? BuildRoot(ToolLayout layout, HashSet<string> used)
    {
        var node = BuildNode(layout, used);
        if (node is null) return null;
        var root = _factory.CreateRootDock();
        root.IsCollapsable = false;
        root.ActiveDockable = node;
        root.VisibleDockables = _factory.CreateList<IDockable>(node);
        foreach (var pin in layout.Pins)
        {
            if (!_entries.ContainsKey(pin.Id) || !used.Add(pin.Id)) continue;
            var pane = OpenPane(pin.Id);
            if (pin.Width is > 0 && pin.Height is > 0)
                pane.PinnedBounds = new DockRect(0, 0, pin.Width.Value, pin.Height.Value);
            Pinned(root, pin.Edge)?.Add(pane);
        }
        return root;
    }

    private IDock? BuildNode(ToolLayout layout, HashSet<string> used)
    {
        IDock dock;
        if (layout.Kind == "center")
        {
            var document = new WorkspaceDocument(_documents)
            {
                Id = "terminal", CanClose = false, CanDrag = false, CanFloat = false, CanPin = false
            };
            dock = new DocumentDock
            {
                IsCollapsable = false, CanDrag = false, CanClose = false, CanFloat = false,
                CanCreateDocument = false, ActiveDockable = document,
                VisibleDockables = _factory.CreateList<IDockable>(document)
            };
        }
        else if (layout.Kind == "group")
        {
            var tabs = layout.Tabs.Where(id => _entries.ContainsKey(id) && used.Add(id)).Select(OpenPane).ToArray();
            if (tabs.Length == 0) return null;
            dock = new ToolDock
            {
                Alignment = layout.Edge, VisibleDockables = _factory.CreateList<IDockable>(tabs),
                ActiveDockable = tabs.FirstOrDefault(t => t.Id == layout.Active) ?? tabs[0]
            };
        }
        else
        {
            var children = _factory.CreateList<IDockable>();
            foreach (var child in layout.Children)
            {
                var next = BuildNode(child, used);
                if (next is null) continue;
                if (children.Count > 0) children.Add(new ProportionalDockSplitter());
                children.Add(next);
            }
            if (children.Count == 0) return null;
            if (children.Count == 1) dock = (IDock)children[0];
            else dock = new ProportionalDock
            {
                Orientation = layout.Kind == "vertical" ? Orientation.Vertical : Orientation.Horizontal,
                VisibleDockables = children
            };
        }
        dock.Proportion = layout.Size is > 0 and <= 1 ? layout.Size.Value : double.NaN;
        return dock;
    }

    private static IList<IDockable>? Pinned(IRootDock root, Alignment edge) => edge switch
    {
        Alignment.Left => root.LeftPinnedDockables, Alignment.Top => root.TopPinnedDockables,
        Alignment.Bottom => root.BottomPinnedDockables, _ => root.RightPinnedDockables
    };

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    internal ToolLayout Capture()
    {
        foreach (var pane in _open.Values) RememberPosition(pane);
        var snapshot = CaptureRoot(_root);
        snapshot.Positions = new(_positions);
        snapshot.Homes = PersistentHomes();
        return snapshot;
    }

    private ToolLayout CaptureRoot(IRootDock root)
    {
        ToolLayout snapshot = CaptureNode((IDock)root.VisibleDockables![0]);
        foreach (var edge in new[] { Alignment.Left, Alignment.Right, Alignment.Top, Alignment.Bottom })
            foreach (var item in Pinned(root, edge) ?? [])
                if (Persistent(item))
                    snapshot.Pins.Add(new(item.Id, edge, Finite(item.PinnedBounds?.Width ?? 0), Finite(item.PinnedBounds?.Height ?? 0)));
        foreach (var window in root.Windows?.ToArray() ?? [])
        {
            if (window.Layout is not { VisibleDockables.Count: > 0 } floating) continue;
            window.Save();
            snapshot.Windows.Add(new(CaptureRoot(floating), Finite(window.X) ?? 0, Finite(window.Y) ?? 0,
                Finite(window.Width) ?? 600, Finite(window.Height) ?? 400));
        }
        return snapshot;
    }

    private bool Persistent(IDockable item) => _entries.TryGetValue(item.Id, out Entry? entry) && entry.Persistent;

    private ToolLayout CaptureNode(IDock dock)
    {
        var size = Finite(dock.Proportion);
        if (dock is IDocumentDock) return new() { Kind = "center", Size = size };
        if (dock is IToolDock group)
            return new() { Size = size, Edge = group.Alignment, Tabs = [.. (dock.VisibleDockables ?? []).Where(Persistent).Select(t => t.Id)],
                Active = dock.ActiveDockable is { } active && Persistent(active) ? active.Id : null };
        return new()
        {
            Size = size, Kind = dock is IProportionalDock { Orientation: Orientation.Vertical } ? "vertical" : "horizontal",
            Children = [.. (dock.VisibleDockables ?? []).OfType<IDock>().Select(CaptureNode)]
        };
    }

    private void Changed()
    {
        if (_changing || _disposed || _root is null) return;
        _revision++;
        if (_store is null) return;
        _save.Stop();
        _save.Start();
    }

    public void Flush()
    {
        _save.Stop();
        if (!_canSave || _disposed || _store is null || _root is null || _drag?.Moving == true) return;
        try { _writing = WriteAsync(_writing, Capture()); }
        catch (Exception ex) { Log.LogWarning(ex, "Could not capture tool windows"); }
    }

    private async Task WriteAsync(Task previous, ToolLayout layout)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await _store!.UpsertAsync(Collection, LayoutKey, layout).ConfigureAwait(false);
        }
        catch (Exception ex) { Log.LogWarning(ex, "Could not save tool windows"); }
    }

    internal void PrepareForExit()
    {
        _drag?.End(cancel: true);
        // 在所属浮窗退出、Dock 移除它们之前取最后一份快照。
        Flush();
        _canSave = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _drag?.End(cancel: true);
        Flush();
        _disposed = true;
        _writing.GetAwaiter().GetResult();
        _changing = true;
        _root?.ExitWindows.Execute(null);
        _host.Layout = null;
        _host.RemoveHandler(InputElement.PointerPressedEvent, GripPressed);
        _host.DataTemplates.Clear();
        foreach (var pane in _open.Values.ToArray()) Forget(pane);
        foreach (var view in _background.Values) view.CloseTool();
        _background.Clear();
    }
}
