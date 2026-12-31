using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;

namespace VelaShell.Docking;

internal sealed partial class ToolWorkspace
{
    // 实际浮窗已承载拖动内容。用 Dock 的公开目标控件和管理器做命中、校验、提交，
    // 无需再启动一次会显示 IToolDock 标签的 DockControl 拖放。
    private sealed class ToolDropTargets(Factory factory, ToolWindow moving, IToolDock source)
    {
        private readonly GlobalDockTarget _global = new() { IsHitTestVisible = false };
        private readonly DockTarget _local = new() { IsHitTestVisible = false, IsGlobalDockAvailable = true };
        private DockControl? _host;
        private Control? _area;
        private IDock? _destination;
        private DockOperation _operation;

        public void Update(PixelPoint screen)
        {
            _destination = null;
            _operation = DockOperation.None;
            var host = FindHost(screen);
            Control? area = null;
            if (host?.Layout is { } root)
            {
                foreach (var dock in Walk(root))
                {
                    if (dock is not (IToolDock or IDocumentDock) ||
                        !factory.VisibleDockableControls.TryGetValue(dock, out var visible) ||
                        visible is not Control { IsEffectivelyVisible: true } view ||
                        !new Rect(view.Bounds.Size).Contains(view.PointToClient(screen))) continue;
                    area = view;
                    break;
                }
            }
            if (host != _host || area != _area)
            {
                if (host != _host) Attach(_global, host);
                Attach(_local, area);
                _host = host;
                _area = area;
                host?.UpdateLayout();
            }
            if (host?.Layout?.VisibleDockables?.FirstOrDefault() is not IDock outer) return;
            var point = host.PointToClient(screen);
            var manager = host.DockManager;
            manager.Position = new DockPoint(point.X, point.Y);
            var absolute = screen.ToPoint(TopLevel.GetTopLevel(host)!.RenderScaling);
            manager.ScreenPosition = new DockPoint(absolute.X, absolute.Y);

            var global = Select(_global, outer, host);
            _local.IsGlobalDockActive = global;
            if (area?.DataContext is IDock inner)
                Select(_local, inner, area);

            bool Select(DockTargetBase guide, IDock dock, Control target)
            {
                bool Available(Point _, DockOperation operation, DragAction action, Visual relativeTo)
                {
                    // 中央区只允许在四边分割，不能把工具插到终端文档列表内。
                    if (operation == DockOperation.Fill && dock is not IToolDock) return false;
                    return manager.IsDockTargetVisible(source, dock, operation)
                        && manager.ValidateDockable(source, dock, action, operation, bExecute: false);
                }
                var operation = guide.GetDockOperation(point, target, host, DragAction.Move,
                    (p, op, action, relativeTo) => _destination is null && Available(p, op, action, relativeTo), Available);
                if (operation is DockOperation.None or DockOperation.Window) return false;
                _destination = dock;
                _operation = operation;
                return true;
            }
        }

        private DockControl? FindHost(PixelPoint screen)
        {
            var hosts = factory.DockControls.OfType<DockControl>().Where(host =>
                host.IsDockingEnabled && host.IsEffectivelyVisible &&
                TopLevel.GetTopLevel(host) is Window { IsVisible: true, WindowState: not WindowState.Minimized } owner &&
                owner != moving && new Rect(host.Bounds.Size).Contains(host.PointToClient(screen))).ToArray();
            if (hosts.Length < 2) return hosts.FirstOrDefault();
            var windows = hosts.Select(TopLevel.GetTopLevel).OfType<Window>().Distinct().ToArray();
            Window.SortWindowsByZOrder(windows);
            return hosts.First(h => TopLevel.GetTopLevel(h) == windows[^1]);
        }

        private static void Attach(DockTargetBase target, Control? anchor)
        {
            if (target.GetVisualParent() is AdornerLayer old)
            {
                old.Children.Remove(target);
                AdornerLayer.SetAdornedElement(target, null);
            }
            if (anchor is null || AdornerLayer.GetAdornerLayer(anchor) is not { } layer) return;
            AdornerLayer.SetAdornedElement(target, anchor);
            layer.Children.Add(target);
        }

        public void Finish(bool commit)
        {
            Attach(_local, null);
            Attach(_global, null);
            if (!commit || _host is null || _destination is null) return;
            // Dock 逐个插入组内工具，默认选中最后一个。保留用户起拖时看到的工具。
            var active = source.ActiveDockable;
            if (_host.DockManager.ValidateDockable(source, _destination, DragAction.Move, _operation, bExecute: true)
                && active?.Owner is IToolDock group && group.ActiveDockable != active)
                factory.SetActiveDockable(active);
        }
    }
}
