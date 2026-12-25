using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Settings;

namespace VelaShell.Docking;

internal sealed partial class ToolWorkspace
{
    private ToolDrag? _drag;

    // 一次手势的来源在按下时确定。Dock 拖出标签时会临时选中相邻项，
    // 松手时再读取 ActiveDockable 已经无法知道用户按下的是哪一项。
    private sealed class ToolDrag
    {
        private readonly ToolWorkspace _workspace;
        private readonly Control _host;
        private readonly IPointer _pointer;
        private readonly ToolWindow? _window;
        private readonly PixelPoint _origin;
        private readonly Point _pressed;
        private readonly PixelPoint _down;
        private readonly List<IDisposable> _overrides = [];
        private bool _moving;
        private bool _released;
        internal IToolDock Group { get; }
        internal Pane? Tab { get; }

        internal ToolDrag(ToolWorkspace workspace, Control host, PointerPressedEventArgs e, IToolDock group, Pane? tab)
        {
            _workspace = workspace;
            _host = host;
            _pointer = e.Pointer;
            Group = group;
            Tab = tab;
            if (tab is null && host is ToolWindow window)
            {
                _window = window;
                _origin = window.Position;
                _pressed = e.GetPosition(window);
                _down = window.PointToScreen(_pressed);
                window.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
            }
            if (host is ToolWindow floating) floating.Closed += Closed;
            host.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
            host.PointerCaptureLost += Lost;
            host.DetachedFromVisualTree += Detached;
            _overrides.Add(InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, key) =>
            {
                if (key.Key == Key.Escape) End(cancel: true);
            }, RoutingStrategies.Tunnel, handledEventsToo: true));
        }

        private void Moved(object? sender, PointerEventArgs e)
        {
            if (_window is not { } window || _released || e.Pointer != _pointer ||
                !e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(window);
            var screen = window.PointToScreen(point);
            var delta = screen - _down;
            if (!_moving)
            {
                if (!DockSettings.IsMinimumDragDistance(point - _pressed)) return;
                _moving = true;
                // 窗口现在始终在指针下。仅在本次拖动中排除自身的落点，
                // 让 Dock 按原有 Z 序命中下方窗口，沿用同一套指示器、预览及提交逻辑。
                foreach (var control in window.GetVisualDescendants().OfType<Control>())
                    if (control.IsSet(DockProperties.IsDropAreaProperty) && DockProperties.GetIsDropArea(control))
                        _overrides.Add(control.SetValue(DockProperties.IsDropAreaProperty, false, BindingPriority.Animation)!);
                // 原生窗口默认不支持透明。只改变控件不透明度会让底色挡住下方的指示器。
                _overrides.Add(window.SetValue(TopLevel.TransparencyLevelHintProperty,
                    [WindowTransparencyLevel.Transparent], BindingPriority.Animation)!);
                _overrides.Add(window.SetValue(Visual.OpacityProperty, .6, BindingPriority.Animation)!);
                _overrides.Add(Window.WindowOpenedEvent.AddClassHandler<DragPreviewWindow>((preview, _) =>
                {
                    if (preview.DataContext == Group)
                        _overrides.Add(preview.SetValue(Visual.OpacityProperty, 0d, BindingPriority.Animation)!);
                }));
            }
            // 同一次路由中的 DockControl 还要把客户区坐标换算成屏幕坐标，提前移动会重复计算位移。
            Dispatcher.UIThread.Post(() =>
            {
                if (_workspace._drag == this && window.IsVisible && window.Position != _origin + delta)
                    window.Position = _origin + delta;
            }, DispatcherPriority.Send);
        }

        private void Released(object? sender, PointerReleasedEventArgs e)
        {
            if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            _released = true;
            // 让工厂在松手事件完成前仍可查到原拖动对象。
            Dispatcher.UIThread.Post(() => End(cancel: false), DispatcherPriority.Send);
        }

        private void Lost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (_released || e.Pointer != _pointer) return;
            // 标签拖出时 Dock 把捕获从标签转交给同一 DockControl。
            if (e.Pointer.Captured is Visual next && TopLevel.GetTopLevel(next) == TopLevel.GetTopLevel(_host)) return;
            End(cancel: true);
        }

        private void Detached(object? sender, VisualTreeAttachmentEventArgs e) => End(cancel: !_released);
        private void Closed(object? sender, EventArgs e) => End(cancel: false);

        internal void End(bool cancel)
        {
            if (_workspace._drag != this) return;
            _workspace._drag = null;
            _host.RemoveHandler(InputElement.PointerMovedEvent, Moved);
            _host.RemoveHandler(InputElement.PointerReleasedEvent, Released);
            _host.PointerCaptureLost -= Lost;
            _host.DetachedFromVisualTree -= Detached;
            if (_host is ToolWindow floating) floating.Closed -= Closed;
            foreach (var value in _overrides) value.Dispose();
            if (cancel && !_released && _moving && _window is { IsVisible: true }) _window.Position = _origin;
        }
    }
}
