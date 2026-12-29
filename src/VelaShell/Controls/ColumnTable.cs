using System.Collections;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace VelaShell.Controls;

/// <summary>表头与行共享一个水平视口，垂直滚动和虚拟化仍由原列表负责。</summary>
public sealed partial class ColumnTable : ScrollViewer
{
    internal sealed record Column<T>(string Key, double Minimum, Func<T, string?>? Text = null,
        double Padding = 0, Func<T, double>? Indent = null);

    private readonly HashSet<ColumnGrid> _rows = [];
    private readonly Dictionary<string, double> _saved = [];
    private ColumnGrid? _header;
    private GridLength[] _defaults = [];
    private double[] _widths = [];
    private double[] _limits = [];
    private string?[] _keys = [];
    private double[] _minimums = [];
    private double _insets;
    private Func<int, Func<string?, double>, double>? _measureCells;
    private Func<Dictionary<string, double>, Task>? _save;
    private Task _pending = Task.CompletedTask;

    /// <summary>与语言、会话无关的表标识。</summary>
    public string TableKey { get; set; } = string.Empty;

    /// <summary>表格和图标、日志等视图共用一个容器时，仅列表模式使用列宽。</summary>
    public static readonly StyledProperty<bool> IsTableVisibleProperty =
        AvaloniaProperty.Register<ColumnTable, bool>(nameof(IsTableVisible), true);

    /// <summary>是否显示表格视图。</summary>
    public bool IsTableVisible
    {
        get => GetValue(IsTableVisibleProperty);
        set => SetValue(IsTableVisibleProperty, value);
    }

    internal double MinimumTableWidth { get; set; }
    internal double MinimumEm { get; set; }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    /// <summary>只让表头和行一起横向滚动。</summary>
    public ColumnTable()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }

    partial void ConfigureHost();

    internal void Define<T>(double insets, params Column<T>?[] columns)
    {
        _insets = insets;
        _keys = columns.Select(c => c?.Key).ToArray();
        _minimums = columns.Select(c => c?.Minimum ?? 0).ToArray();
        _measureCells = (index, measure) =>
        {
            if (columns[index] is not { Text: { } text } spec) return 0;
            // 仅双击时访问当前数据源，不展开分组或创建离屏行控件。
            IEnumerable? items = GetItems?.Invoke() ?? this.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault()?.Items;
            double widest = 0;
            if (items is null) return widest;
            foreach (T row in items.OfType<T>())
            {
                widest = Math.Max(widest, measure(text(row)) + spec.Padding + (spec.Indent?.Invoke(row) ?? 0));
                if (widest >= MaxColumnWidth) break;
            }
            return widest;
        };
    }

    internal Func<IEnumerable?>? GetItems { get; set; }
    internal const double MaxColumnWidth = 8192;

    internal void Remember(Func<Task<Dictionary<string, double>?>> load, Func<Dictionary<string, double>, Task> save)
    {
        _save = save;
        _pending = RestoreAsync(load);
    }

    private async Task RestoreAsync(Func<Task<Dictionary<string, double>?>> load)
    {
        try
        {
            var saved = await load();
            if (saved is null) return;
            for (int i = 0; i < _keys.Length; i++)
                if (_keys[i] is { } key && saved.TryGetValue(key, out double width)
                    && width > 0 && width <= MaxColumnWidth)
                    _saved.TryAdd(key, Math.Max(_minimums[i], width)); // 慢读不能覆盖已拖过的列。
            InvalidateMeasure();
        }
        catch
        {
            // 本地布局损坏或插件退出时仍可使用默认布局。
        }
    }

    private async Task SaveAsync(Task previous)
    {
        await previous;
        try
        {
            if (_save is not null) await _save(new(_saved));
        }
        catch
        {
            // 与窗口尺寸记忆一致，存储不可用时仍能调整当前窗口。
        }
    }

    internal void Attach(ColumnGrid grid)
    {
        if (!grid.IsHeader)
        {
            // 横向 StackPanel 会按无限宽度测量图标和文字，缩窄时不要画到下一格。
            foreach (var panel in grid.Children.OfType<StackPanel>()) panel.ClipToBounds = true;
            _rows.Add(grid);
            Apply(grid);
            return;
        }
        if (_header == grid) return;
        _header = grid;
        if (_keys.Length == 0) ConfigureHost();
        if (_keys.Length != grid.ColumnDefinitions.Count)
            throw new InvalidOperationException($"Column count mismatch: {TableKey}");
        _defaults = grid.ColumnDefinitions.Select(c => c.Width).ToArray();
        _limits = grid.ColumnDefinitions.Select(c => c.MaxWidth).ToArray();
        _widths = new double[_keys.Length];
        foreach (var label in grid.Children.OfType<TextBlock>())
        {
            // 右对齐的标题也要留出分隔线，窄列截断在拖动柄之前。
            var margin = label.Margin;
            double left = label.HorizontalAlignment == HorizontalAlignment.Center ? Math.Max(6, margin.Left) : margin.Left;
            label.Margin = new Thickness(left, margin.Top, Math.Max(6, margin.Right), margin.Bottom);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        for (int i = 0; i < _keys.Length; i++)
        {
            if (_keys[i] is not { } key) continue; // 无标题的复选框、行操作等保留原宽。
            int index = i;
            var grip = new ColumnGrip { Tag = key, Width = 6, HorizontalAlignment = HorizontalAlignment.Right };
            grip.Configure(() => _widths[index], width =>
            {
                _saved[key] = Math.Clamp(Math.Round(width), _minimums[index], MaxColumnWidth);
                InvalidateMeasure();
            }, () => Fit(index), () => _pending = SaveAsync(_pending));
            Grid.SetColumn(grip, i);
            grid.Children.Add(grip);
        }
        InvalidateMeasure();
    }

    internal void Detach(ColumnGrid grid) => _rows.Remove(grid);

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsTableVisibleProperty)
        {
            HorizontalScrollBarVisibility = IsTableVisible ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            if (!IsTableVisible && Content is Control child)
            {
                child.ClearValue(WidthProperty);
                Offset = default;
            }
            InvalidateMeasure();
        }
        if (change.Property == FontSizeProperty) InvalidateMeasure();
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        if (IsTableVisible && _header is not null && Content is Control child)
        {
            double viewport = double.IsFinite(availableSize.Width) ? availableSize.Width : Viewport.Width;
            double inset = _insets + (_defaults.Length - 1) * _header.ColumnSpacing;
            double space = Math.Max(viewport, Math.Max(MinimumTableWidth, Math.Ceiling(MinimumEm * FontSize))) - inset;
            double stars = 0;
            foreach (var size in _defaults)
                if (size.IsStar) stars += size.Value;
                else space -= size.Value;

            // 只按出厂比例分配未改动的星号列。拖宽任何一列都不会挤窄下一列。
            bool changed = false;
            double total = inset;
            for (int i = 0; i < _defaults.Length; i++)
            {
                double width = _defaults[i].Value;
                if (_defaults[i].IsStar)
                {
                    double share = Math.Min(_limits[i], Math.Round(space * width / stars));
                    stars -= width;
                    space -= share;
                    width = share;
                }
                if (_keys[i] is { } key && _saved.TryGetValue(key, out double saved)) width = saved;
                width = Math.Max(_minimums[i], width);
                changed |= _widths[i] != width;
                total += _widths[i] = width;
            }
            if (changed)
            {
                Apply(_header);
                foreach (var row in _rows) Apply(row);
            }
            child.Width = Math.Max(viewport, total);
        }
        return base.MeasureOverride(availableSize);
    }

    private void Apply(ColumnGrid grid)
    {
        if (_widths.Length == 0) return;
        // 表格比视口窄时让多余空间留在右侧，避免 Grid 把舍入余量摊给每一列。
        grid.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Width = _widths.Sum() + (_widths.Length - 1) * grid.ColumnSpacing;
        for (int i = 0; i < _widths.Length; i++)
        {
            var column = grid.ColumnDefinitions[i];
            column.MaxWidth = double.PositiveInfinity;
            column.Width = new GridLength(_widths[i]);
        }
    }

    private static IEnumerable<TextBlock> Labels(ColumnGrid grid, int index) =>
        grid.Children.Where(c => Grid.GetColumn(c) == index).SelectMany(c => c.GetSelfAndVisualDescendants().OfType<TextBlock>());

    private double Fit(int index)
    {
        double header = Labels(_header!, index).Sum(t => Measure(t.Text, t));
        var cell = _rows.Select(r => Labels(r, index).MaxBy(t => t.FontSize)).FirstOrDefault(t => t is not null);
        double body = _measureCells!(index, text => Measure(text, cell));
        return Math.Ceiling(Math.Max(header + 16, body + 10));
    }

    private double Measure(string? value, TextBlock? label)
    {
        if (string.IsNullOrEmpty(value)) return 0;
        var face = label is null ? new Typeface(FontFamily) :
            new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
        return MeasureText(value, face, label?.FontSize ?? FontSize);
    }

    internal static double MeasureText(string value, Typeface face, double fontSize)
    {
        var text = new FormattedText(value.Length > 4096 ? value[..4096] : value, CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, face, fontSize, Brushes.Transparent);
        return text.WidthIncludingTrailingWhitespace;
    }
}

/// <summary>在可视树中注册表头和实际生成的行，复用行时重新应用当前宽度。</summary>
public sealed class ColumnGrid : Grid
{
    private ColumnTable? _table;

    /// <summary>仅表头生成拖动柄。</summary>
    public bool IsHeader { get; set; }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(Grid);

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _table = this.FindAncestorOfType<ColumnTable>();
        _table?.Attach(this);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _table?.Detach(this);
        _table = null;
        base.OnDetachedFromVisualTree(e);
    }
}

/// <summary>只捕获左键，右键菜单和表头其余区域的排序照常处理。</summary>
public sealed class ColumnGrip : Border
{
    private Func<double>? _read;
    private Action<double>? _resize;
    private Func<double>? _fit;
    private Action? _commit;
    private IPointer? _pointer;
    private double _origin;
    private bool _changed;

    /// <summary>留出可点击的透明区域。</summary>
    public ColumnGrip()
    {
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        ZIndex = 1;
        var line = new Border { Width = 1, Margin = new Thickness(0, 2), IsHitTestVisible = false };
        line.Bind(BackgroundProperty, this.GetResourceObservable("VelaBorderSecondary"));
        Child = line;
    }

    internal void Configure(Func<double> read, Action<double> resize, Func<double> fit, Action commit)
        => (_read, _resize, _fit, _commit) = (read, resize, fit, commit);

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!IsEffectivelyEnabled || _read is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            _resize!(_fit!());
            _commit!();
            return;
        }
        _pointer = e.Pointer;
        _origin = e.GetPosition(null).X - _read();
        _changed = false;
        e.Pointer.Capture(this);
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer != _pointer || !IsEffectivelyEnabled) return;
        _resize!(e.GetPosition(null).X - _origin);
        _changed = true;
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pointer) return;
        e.Handled = true;
        e.Pointer.Capture(null);
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _pointer = null;
        if (_changed) _commit!();
        _changed = false;
        base.OnPointerCaptureLost(e);
    }
}
