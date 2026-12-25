using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Dock.Settings;
using Dock.Model.Core;

namespace VelaShell.Docking.Controls;

/// <summary>窄工具组内，给两侧工作区指示器各留出一个图标的位置。</summary>
internal sealed class ToolDockCross : Decorator
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        double available = Math.Min(finalSize.Width, finalSize.Height);
        double size = Math.Min(available, Math.Clamp(available - 112, 78, 144));
        Child?.Arrange(new Rect((finalSize.Width - size) / 2, (finalSize.Height - size) / 2, size, size));
        return finalSize;
    }
}

/// <summary>工具停靠缩略图。Dock 负责命中检测和合法性，只有对应的预览亮起时才强调图标。</summary>
internal sealed class ToolDockGuide : TemplatedControl
{
    public static readonly StyledProperty<double> PreviewOpacityProperty =
        AvaloniaProperty.Register<ToolDockGuide, double>(nameof(PreviewOpacity));

    public double PreviewOpacity
    {
        get => GetValue(PreviewOpacityProperty);
        set => SetValue(PreviewOpacityProperty, value);
    }

    static ToolDockGuide() => AffectsRender<ToolDockGuide>(
        PreviewOpacityProperty, BackgroundProperty, ForegroundProperty, BorderBrushProperty);

    public override void Render(DrawingContext context)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 8 || Foreground is not { } accent) return;
        bool active = PreviewOpacity > 0;
        using var transform = context.PushTransform(Matrix.CreateScale(size / 44, size / 44) *
            Matrix.CreateTranslation((Bounds.Width - size) / 2, (Bounds.Height - size) / 2));
        var frame = new Rect(1, 1, 42, 42);
        context.DrawRectangle(Background, new Pen(active ? accent : BorderBrush, active ? 2 : 1), frame, 5, 5);
        if (active)
        {
            using var tint = context.PushOpacity(.18);
            context.DrawRectangle(accent, null, frame, 5, 5);
        }

        var outline = new Pen(accent, 1.5);
        context.DrawRectangle(null, outline, new Rect(7, 7, 30, 30), 1, 1);
        context.FillRectangle(accent, new Rect(7, 7, 30, 5));
        var direction = DockProperties.GetIndicatorDockOperation(this);
        var region = direction switch
        {
            DockOperation.Left => new Rect(7, 12, 15, 25),
            DockOperation.Right => new Rect(22, 12, 15, 25),
            DockOperation.Top => new Rect(7, 12, 30, 12.5),
            DockOperation.Bottom => new Rect(7, 24.5, 30, 12.5),
            _ => new Rect(7, 12, 30, 25)
        };
        using (context.PushOpacity(active ? .65 : .26))
            context.FillRectangle(accent, region);
        var divider = new Pen(accent, 1, DashStyle.Dash);
        if (direction is DockOperation.Left or DockOperation.Right)
            context.DrawLine(divider, new Point(22, 12), new Point(22, 37));
        else if (direction is DockOperation.Top or DockOperation.Bottom)
            context.DrawLine(divider, new Point(7, 24.5), new Point(37, 24.5));
    }
}
