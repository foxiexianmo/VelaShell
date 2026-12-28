using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace VelaShell.Controls;

/// <summary>
/// 在有限宽度内按控件顺序排版。弹性项先退到可用下限，其余控件按组换行。
/// 文件栏和聊天面板也用于非工具窗口，在这些位置仍交给原来的 Grid。
/// </summary>
internal sealed class AdaptiveToolBar : Grid
{
    // 插件和宿主分别编译此控件。只用 Avalonia 和 BCL 类型传递工具区的布局信息。
    internal const string LayoutKey = "VelaShell.ToolBarMeasurements";
    private Dictionary<Control, Size>? _measurements;
    private readonly List<(Control Item, Rect Slot)> _slots = [];
    private double _rowsHeight;
    private double _labelledWidth;
    private double _labelledFontSize;
    private bool Adaptive => !DockOnly || _measurements is not null;
    protected override Type StyleKeyOverride => typeof(Grid);

    public bool DockOnly { get; set; }
    public bool CompactLabels { get; set; }
    /// <summary>从此子控件索引开始靠右对齐。隐藏项保留原索引。</summary>
    public int RightFrom { get; set; } = int.MaxValue;
    // 与 Grid.ColumnSpacing 分开，DockOnly 的原始网格可能已经包含间隔列。
    public double ItemSpacing { get; set; }
    public double LineGap { get; set; } = 4;

    public static readonly AttachedProperty<double> FlexProperty =
        AvaloniaProperty.RegisterAttached<AdaptiveToolBar, Control, double>("Flex", double.NaN);
    public static double GetFlex(Control item) => item.GetValue(FlexProperty);
    public static void SetFlex(Control item, double minimum) => item.SetValue(FlexProperty, minimum);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (var ancestor in this.GetVisualAncestors().OfType<Control>())
        {
            if (ancestor.Classes.Contains("tool-surface") &&
                ancestor.Resources.TryGetValue(LayoutKey, out var value) && value is Dictionary<Control, Size> sizes)
            {
                _measurements = sizes;
                break;
            }
        }
        InvalidateMeasure();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _measurements?.Remove(this);
        _measurements = null;
        Classes.Remove("compact");
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!Adaptive || !double.IsFinite(availableSize.Width))
        {
            _slots.Clear();
            return base.MeasureOverride(availableSize);
        }

        double width = availableSize.Width;
        _slots.Clear();
        double y = 0, used = 0, widest = 0, required = 0;
        int first = 0, trailing = int.MaxValue, flexible = 0;

        void FinishRow()
        {
            if (first == _slots.Count) return;
            double spare = Math.Max(0, width - used);
            double x = 0, height = 0;
            for (int i = first; i < _slots.Count; i++)
            {
                var (child, slot) = _slots[i];
                double w = slot.Width;
                if (!double.IsNaN(GetFlex(child)))
                {
                    double share = Math.Min(spare / flexible--, Math.Max(0, child.MaxWidth + child.Margin.Left + child.Margin.Right - w));
                    w += share;
                    spare -= share;
                    child.Measure(new Size(w, double.PositiveInfinity));
                }
                // 保留普通按钮的自然测量宽度。用图标宽度再次约束会让恢复文字时
                // DesiredSize 不变，父栏收不到尺寸变化，文字就会被按钮裁掉。
                else if (child is WrapPanel && child.DesiredSize.Width > w)
                    child.Measure(new Size(w, double.PositiveInfinity));
                height = Math.Max(height, child.DesiredSize.Height);
                _slots[i] = (child, new Rect(x, y, w, child.DesiredSize.Height));
                x += w + ItemSpacing;
            }
            for (int i = first; i < _slots.Count; i++)
            {
                var (child, slot) = _slots[i];
                _slots[i] = (child, new Rect(slot.X + (i >= trailing ? spare : 0),
                    y + (height - slot.Height) / 2, slot.Width, slot.Height));
            }
            y += height + LineGap;
            first = _slots.Count;
            used = 0;
        }

        for (int i = 0; i < Children.Count; i++)
        {
            var item = Children[i];
            if (!item.IsVisible || item is Avalonia.Controls.Primitives.Popup) continue;
            double minimum = GetFlex(item);
            bool flex = !double.IsNaN(minimum);
            if (!flex) item.Measure(Size.Infinity);
            double w = flex ? Math.Max(minimum, item.MinWidth) + item.Margin.Left + item.Margin.Right : item.DesiredSize.Width;
            required += (required > 0 ? ItemSpacing : 0) + w;
            // WrapPanel 内的按钮先尽量成组，整组比整行还宽才允许拆开。
            if (!flex && item is WrapPanel group)
            {
                w = Math.Min(w, width);
                foreach (var button in group.Children)
                    if (button.IsVisible) widest = Math.Max(widest, button.DesiredSize.Width);
            }
            else widest = Math.Max(widest, w);
            if (used > 0 && used + ItemSpacing + w > width) FinishRow();
            if (i >= RightFrom && trailing == int.MaxValue) trailing = _slots.Count;
            if (flex) flexible++;
            used += (used > 0 ? ItemSpacing : 0) + w;
            _slots.Add((item, new Rect(0, 0, w, 0)));
        }
        FinishRow();
        _rowsHeight = Math.Max(0, y - LineGap);
        // 切换样式时，按钮和统计图标的尺寸分批更新。只缓存完整文字态的单行宽度。
        if (CompactLabels && !Classes.Contains("compact"))
        {
            _labelledWidth = required;
            _labelledFontSize = GetValue(TextBlock.FontSizeProperty);
        }
        if (_measurements is not null)
            _measurements[this] = new Size(Math.Max(0, widest - width), _rowsHeight + Margin.Top + Margin.Bottom);
        return new Size(width, _rowsHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!Adaptive || _slots.Count == 0) return base.ArrangeOverride(finalSize);
        var offset = new Vector(0, Math.Max(0, (finalSize.Height - _rowsHeight) / 2));
        foreach (var (item, slot) in _slots) item.Arrange(slot.Translate(offset));
        if (CompactLabels)
            Classes.Set("compact", finalSize.Width < _labelledWidth && _labelledFontSize == GetValue(TextBlock.FontSizeProperty));
        return finalSize;
    }
}
