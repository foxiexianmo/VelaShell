using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Settings;
using Orientation = Dock.Model.Core.Orientation;

namespace VelaShell.Docking;

internal sealed partial class ToolWorkspace
{
    private ToolDrag? _drag;

    // 捕获放在起拖窗口上。工具改挂到新浮窗后，原标签和标题可能已经离开可视树。
    private sealed class ToolDrag
    {
        private readonly ToolWorkspace _workspace;
        private readonly Window _input;
        private readonly IPointer _pointer;
        private readonly Control? _strip;
        private readonly Point _pressed;
        private readonly PixelPoint _down;
        private readonly IDisposable _escape;
        private ToolDropTargets? _targets;
        private bool _released;
        private ToolWindow? _window;
        private PixelPoint _origin;
        private IDisposable? _opacity;
        private IDisposable? _transparency;
        private int _index;
        private IDock? _neighbor;
        private DockOperation _side;
        private (IDock Dock, double Share)[] _shares = [];
        internal IToolDock Group { get; }
        internal Pane? Tab { get; }
        internal bool Detaching { get; private set; }
        internal bool Moving => _window is not null;

        internal ToolDrag(ToolWorkspace workspace, Window input, PointerPressedEventArgs e,
            IToolDock group, Pane? tab, Control? strip)
        {
            _workspace = workspace;
            _input = input;
            _pointer = e.Pointer;
            _pressed = e.GetPosition(input);
            _down = input.PointToScreen(_pressed);
            _strip = strip;
            Group = group;
            Tab = tab;
            if (OperatingSystem.IsWindows())
                input.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
            input.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
            input.PointerCaptureLost += Lost;
            input.Closed += Closed;
            _escape = InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, key) =>
            {
                if (key.Key != Key.Escape) return;
                if (Moving) key.Handled = true;
                End(cancel: true);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private void Moved(object? sender, PointerEventArgs e)
        {
            if (_released || e.Pointer != _pointer || !e.GetCurrentPoint(_input).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(_input);
            var screen = _input.PointToScreen(point);
            if (!Moving)
            {
                // 标签条内仍由 Dock 处理点击和重排。只有离开标签条才把按下的工具单独拖出。
                if (_strip is not null && new Rect(_strip.Bounds.Size).Contains(e.GetPosition(_strip))) return;
                if (!DockSettings.IsMinimumDragDistance(point - _pressed)) return;
                if (!Start(screen))
                {
                    End(cancel: true);
                    return;
                }
            }
            e.Handled = true;
            MoveTo(screen);
        }

        private bool Start(PixelPoint screen)
        {
            var factory = _workspace._factory;
            if (!factory.VisibleDockableControls.TryGetValue(Group, out var visual) || visual is not Control area
                || !area.IsEffectivelyVisible || !Group.CanDrag || Tab is { CanDrag: false }) return false;
            var anchor = area.PointToScreen(default);
            var size = area.Bounds.Size;
            // 从底部标签拖出时把指针放在新标题行上，避免整窗出现在鼠标上方。
            if (Tab is not null)
                anchor = new(anchor.X, _down.Y - (int)Math.Round(12 * _input.RenderScaling));
            _pointer.Capture(_input);
            if (_input is ToolWindow floating && Tab is null)
            {
                _window = floating;
                _origin = floating.Position;
            }
            else
            {
                IDockable item = Tab is null ? Group : Tab;
                if (item.Owner is not IDock parent || parent.VisibleDockables is not { } children ||
                    !item.CanFloat || (_index = children.IndexOf(item)) < 0) return false;
                RememberSplit(parent, children);
                _origin = anchor;
                var position = _origin + (screen - _down);
                Detaching = true;
                try
                {
                    factory.SplitToWindow(parent, item, position.X, position.Y, size.Width, size.Height);
                }
                finally { Detaching = false; }
                if (factory.FindRoot(item, _ => true)?.Window?.Host is not ToolWindow created || created == _input)
                    return false;
                _window = created;
                _input.UpdateLayout();
                created.UpdateLayout();
            }
            // 单标签拆出后属于新的工具组，后续预览和松手都以这个组为准。
            if ((Tab is null ? Group : Tab.Owner) is not IToolDock source) return false;
            _targets = new(factory, _window, source);
            _transparency = _window.SetValue(TopLevel.TransparencyLevelHintProperty,
                [WindowTransparencyLevel.Transparent], BindingPriority.Animation);
            _opacity = _window.SetValue(Visual.OpacityProperty, .6, BindingPriority.Animation);
            return true;
        }

        private void MoveTo(PixelPoint screen)
        {
            if (_window is not { IsVisible: true } window) return;
            var position = _origin + (screen - _down);
            if (window.Position != position) window.Position = position;
            _targets?.Update(screen);
        }

        private void Released(object? sender, PointerReleasedEventArgs e)
        {
            if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            _released = true;
            if (!Moving)
            {
                // 标签栏内重排和其他平台的拖放仍由 Dock 完成，工厂在松手路由中需要原标签。
                Dispatcher.UIThread.Post(() => End(cancel: false), DispatcherPriority.Send);
                return;
            }
            e.Handled = true;
            MoveTo(_input.PointToScreen(e.GetPosition(_input)));
            End(cancel: false);
        }

        private void Lost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (_released || e.Pointer != _pointer || Detaching) return;
            if (_pointer.Captured is Visual next && TopLevel.GetTopLevel(next) == _input) return;
            End(cancel: true);
        }

        private void Closed(object? sender, EventArgs e) => End(cancel: true);

        internal void End(bool cancel)
        {
            if (_workspace._drag != this) return;
            _workspace._drag = null;
            _input.RemoveHandler(InputElement.PointerMovedEvent, Moved);
            _input.RemoveHandler(InputElement.PointerReleasedEvent, Released);
            _input.PointerCaptureLost -= Lost;
            _input.Closed -= Closed;
            _escape.Dispose();
            _opacity?.Dispose();
            _transparency?.Dispose();
            if (_pointer.Captured == _input && (Moving || cancel)) _pointer.Capture(null);
            if (_window is null) return;
            _targets?.Finish(!cancel);
            if (cancel && _window.IsVisible) Undo(_window);
            _workspace.Changed();
        }

        // 只记录被拆出的这一处分割。取消时复用原工具组，不重新载入整个布局。
        private void RememberSplit(IDock parent, IList<IDockable> children)
        {
            if (Tab is not null || parent is not IProportionalDock split) return;
            _shares = children.OfType<IDock>().Select(d => (d, d.Proportion)).ToArray();
            _neighbor = children.Skip(_index + 1).OfType<IDock>().FirstOrDefault()
                ?? children.Take(_index).OfType<IDock>().LastOrDefault();
            if (_neighbor is null) return;
            bool before = _index < children.IndexOf(_neighbor);
            _side = split.Orientation == Orientation.Horizontal
                ? before ? DockOperation.Left : DockOperation.Right
                : before ? DockOperation.Top : DockOperation.Bottom;
        }

        private void Undo(ToolWindow window)
        {
            var factory = _workspace._factory;
            if (window == _input)
            {
                window.Position = _origin;
                return;
            }
            if (Tab is { } tab && Group.VisibleDockables is { Count: > 0 } items &&
                Group.Owner is IDock parent && parent.VisibleDockables?.Contains(Group) == true)
            {
                factory.RemoveDockable(tab, true);
                factory.InsertDockable(Group, tab, Math.Min(_index, items.Count));
                factory.SetActiveDockable(tab);
            }
            else if (_neighbor is not null && Walk(_workspace._root).Contains(_neighbor))
            {
                factory.RemoveDockable(Group, true);
                factory.SplitToDock(_neighbor, Group, _side);
                foreach (var (dock, share) in _shares)
                    dock.Proportion = dock.CollapsedProportion = share;
            }
            else if (window.Window?.Layout is { } layout)
                _workspace.RestoreTools(Walk(layout).OfType<Pane>().ToArray());
        }
    }
}
