using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using VelaShell.Controls;

namespace VelaShell.Docking;

/// <summary>只在工具内容无法再收缩时滚动。内部列表始终按有限视口测量，保留虚拟化。</summary>
internal sealed class ToolPaneScrollViewer : ScrollViewer
{
    private readonly Surface _surface;
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    internal ToolPaneScrollViewer(string id, Control view)
    {
        HorizontalScrollBarVisibility = VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _surface = new Surface(id) { Child = new ReparentingHost { Target = view } };
        Content = _surface;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_surface.Constraint != availableSize)
        {
            _surface.Constraint = availableSize;
            _surface.InvalidateMeasure();
        }
        return base.MeasureOverride(availableSize);
    }

    private sealed class Surface : Decorator
    {
        private readonly Dictionary<Control, Size> _bars = [];
        private readonly Size _minimum;
        private double _rightGutter;
        internal Size Constraint { get; set; }

        internal Surface(string id)
        {
            Classes.Add("tool-surface");
            Resources[AdaptiveToolBar.LayoutKey] = _bars;
            // 只预留不可压缩的控件、表头及一行正文。功能栏的实际高度另计。
            // 隧道、传输及 X Server 已有整页纵向滚动。
            _minimum = id.Split('.')[0] switch
            {
                "search" => new(124, 9),
                "files" => new(152, 68),
                "history" => new(144, 68),
                "channels" => new(146, 152),
                "palette" => new(136, 64),
                "plugins" => new(192, 180),
                "processes" => new(156, 160),
                "monitor" => new(156, 490), // 左侧导航、采样间隔和图表共用纵向视口
                "trace" => new(156, 126),
                "ai" => new(156, 120),
                "quick" => new(136, 102),
                "explorer" => new(130, 80),
                "recent" => new(96, 32),
                "words" => new(136, 28),
                "tunnel" or "xserver" or "transfers" => new(148, 0),
                _ => new(136, 48)
            };
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var viewport = new Size(double.IsFinite(Constraint.Width) ? Constraint.Width : _minimum.Width,
                                    double.IsFinite(Constraint.Height) ? Constraint.Height : _minimum.Height);
            _rightGutter = 0;
            var size = ContentSize(viewport);
            if (size.Height > viewport.Height)
            {
                // 展开时的 16px 滑道不能挡住列表自身的滚动条、操作按钮和右侧读数。
                _rightGutter = 20;
                size = ContentSize(new Size(Math.Max(0, viewport.Width - _rightGutter), viewport.Height));
            }
            return new Size(size.Width + _rightGutter, size.Height);
        }

        private Size ContentSize(Size viewport)
        {
            var extent = new Size(Math.Max(viewport.Width, _minimum.Width), Math.Max(viewport.Height, _minimum.Height));
            // 先按真实宽度分行，再给正文留出空间。只有单项比整行更宽时才扩大内容区。
            for (int pass = 0; pass < 3; pass++)
            {
                Child!.Measure(extent);
                double width = extent.Width, height = _minimum.Height;
                foreach (var (bar, size) in _bars)
                {
                    if (!bar.IsEffectivelyVisible) continue;
                    width = Math.Max(width, extent.Width + size.Width);
                    if (_minimum.Height > 0) height += size.Height;
                }
                var next = new Size(width, Math.Max(height, viewport.Height));
                if (next == extent) break;
                extent = next;
            }
            return extent;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Child!.Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - _rightGutter), finalSize.Height));
            return finalSize;
        }
    }
}
