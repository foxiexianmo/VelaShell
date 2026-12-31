using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Reactive;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Microsoft.Extensions.DependencyInjection;
using VelaShell.Core.Models;
using VelaShell.Services;

namespace VelaShell.Views;

public partial class RemoteFileEditorView
{
    private static readonly EditorZoom FallbackZoom = new(null);
    internal EditorZoom Zoom { get; init; } =
        (Application.Current as App)?.Services?.GetService<EditorZoom>() ?? FallbackZoom;
    private IDisposable? _baseSizeSubscription;
    private double _baseSize = AppearanceOptions.DefaultUiFontSize;
    private double _wheel;
    private Point? _zoomPoint;
    private int _zoomGeneration;

    private void AttachZoom()
    {
        Zoom.Changed += ApplyZoom;
        _baseSizeSubscription = this.GetResourceObservable("VelaUiFontSize").Subscribe(new AnonymousObserver<object?>(value =>
        {
            if (value is double size && size > 0) _baseSize = size;
            ApplyZoom();
        }));
        Editor.AddHandler(PointerWheelChangedEvent, ZoomWheel, RoutingStrategies.Tunnel);
        FireAndForget.Run(Zoom.LoadAsync);
    }

    private void DetachZoom()
    {
        Zoom.Changed -= ApplyZoom;
        _baseSizeSubscription?.Dispose();
        Editor.RemoveHandler(PointerWheelChangedEvent, ZoomWheel);
    }

    private void ZoomWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != Avalonia.Input.KeyModifiers.Control || e.Delta.Y == 0 ||
            (e.Source as Visual)?.FindAncestorOfType<SearchPanel>(includeSelf: true) is not null) return;
        e.Handled = true;
        if (Math.Sign(_wheel) != Math.Sign(e.Delta.Y)) _wheel = 0;
        _wheel += e.Delta.Y;
        int steps = (int)Math.Truncate(_wheel);
        if (steps == 0) return;
        _wheel -= steps;
        _zoomPoint = e.GetPosition(Editor.TextArea.TextView);
        try { Zoom.Adjust(steps); }
        finally { _zoomPoint = null; }
    }

    private void ApplyZoom()
    {
        double next = _baseSize * Zoom.Percent / 100;
        if (_closed || Math.Abs(next - Editor.FontSize) < 0.001) return;
        var view = Editor.TextArea.TextView;
        var scroll = Editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var point = _zoomPoint ?? default;
        var before = scroll?.Offset ?? default;
        var anchor = view.VisualLinesValid ? view.GetPosition(point + before) : null;
        double factor = next / Editor.FontSize;
        int generation = ++_zoomGeneration;
        long revision = _revision;
        Editor.FontSize = next;
        if (scroll is null || view.Bounds.Height <= 0) return;

        // 字体变化会重新折行。重新定位鼠标下的文档位置，其他窗口保持各自的首行。
        void Restore()
        {
            if (_closed || generation != _zoomGeneration || revision != _revision) return;
            Editor.UpdateLayout();
            var offset = (before + new Vector(point.X, point.Y)) * factor - new Vector(point.X, point.Y);
            if (anchor is { } position && position.Line <= Editor.Document.LineCount)
            {
                var location = view.GetVisualPosition(position, VisualYPosition.LineTop);
                offset = new Vector(location.X - point.X, location.Y - point.Y);
            }
            scroll.Offset = new Vector(Math.Clamp(offset.X, 0, Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width)),
                Math.Clamp(offset.Y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
        }
        Restore();
        Dispatcher.UIThread.Post(Restore, DispatcherPriority.Loaded);
    }
}
