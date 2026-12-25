using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Microsoft.Extensions.Logging;
using VelaShell.Core.Logging;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.ViewModels;

namespace VelaShell.Views;

internal sealed class WordColorsView : UserControl
{
    private static readonly ILogger Log = AppLog.For("WordColors");
    private readonly WordColorsViewModel _model;
    private readonly TreeView _tree = new();
    private readonly TextBlock _message = new() { Margin = new(8), TextWrapping = TextWrapping.Wrap };
    private int _version;

    internal WordColorsView(WordColorsViewModel model)
    {
        _model = model;
        _message.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("VelaTextSecondary"));
        Content = new Panel { Children = { _tree, _message } };
        AttachedToVisualTree += (_, _) => Refresh();
    }

    internal void Refresh() => FireAndForget.Run(async () =>
    {
        int version = ++_version;
        try
        {
            var rows = await _model.LoadAsync();
            if (version != _version) return;
            var expanded = _tree.Items.OfType<TreeViewItem>().Where(i => i.IsExpanded).Select(i => i.Tag).ToHashSet();
            _tree.Items.Clear();
            _message.IsVisible = rows.Count == 0;
            _message.Text = Strings.Get("Workbench_EmptyConnections");
            foreach (var row in rows)
            {
                var group = new TreeViewItem { Header = row.Title, Tag = row.Id };
                if (row.Rules.Count == 0)
                    group.Items.Add(new TreeViewItem { Header = Strings.Get("Workbench_EmptyColors"), IsEnabled = false });
                foreach (var rule in row.Rules)
                {
                    var line = new DockPanel { LastChildFill = true };
                    var pickers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                    pickers.Children.Add(Swatch(row.Id, rule, true));
                    pickers.Children.Add(Swatch(row.Id, rule, false));
                    DockPanel.SetDock(pickers, Avalonia.Controls.Dock.Right);
                    line.Children.Add(pickers);
                    line.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(rule.Name) ? rule.Pattern : rule.Name,
                        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 0, 8, 0),
                        VerticalAlignment = VerticalAlignment.Center, Opacity = rule.Enabled ? 1 : .6
                    });
                    ToolTip.SetTip(line, rule.Pattern);
                    group.Items.Add(new TreeViewItem { Header = line });
                }
                group.IsExpanded = expanded.Contains(row.Id);
                _tree.Items.Add(group);
            }
        }
        catch (Exception ex) { Error(ex); }
    });

    private Button Swatch(Guid profile, OutputRule rule, bool foreground)
    {
        int? selected = foreground ? rule.Foreground : rule.Background;
        string label = foreground ? Strings.Get("OutRule_Foreground") : Strings.Get("OutRule_Background");
        var flyout = new Flyout();
        var trigger = ColorButton(_model.Palette.FirstOrDefault(c => c.Index == selected) ?? _model.Palette[0], label);
        trigger.Flyout = flyout;
        // 大量连接展开时也只为用户点开的色块创建 ColorView。
        flyout.Opening += (_, _) => flyout.Content = PalettePicker(_model.Palette, color => FireAndForget.Run(async () =>
        {
            flyout.Hide();
            try
            {
                bool changed = await _model.ChangeAsync(profile, rule.Id, foreground, color.Index);
                Refresh();
                if (!changed) Log.LogInformation("The selected output rule is no longer available");
            }
            catch (Exception ex) { Error(ex); }
        }));
        return trigger;
    }

    internal static Control PalettePicker(IReadOnlyList<OutputRulePaletteChoice> palette, Action<OutputRulePaletteChoice> choose)
    {
        var slots = palette.Where(p => p.Index.HasValue && p.Swatch is ISolidColorBrush).ToArray();
        var picker = new ColorView
        {
            Palette = null, Color = default, PaletteColumnCount = 4,
            PaletteColors = slots.Select(p => ((ISolidColorBrush)p.Swatch!).Color).ToArray(),
            SelectedIndex = (int)ColorViewTab.Palette,
            IsColorPaletteVisible = true, IsColorSpectrumVisible = false, IsColorComponentsVisible = false,
            IsColorPreviewVisible = false, IsHexInputVisible = false, IsAlphaVisible = false
        };
        // ANSI 槽位可能同色。按内置色板实际选中项取下标，避免由 RGB 反查时丢失亮色索引。
        picker.AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, e) =>
        {
            if (e.Source is ListBox { SelectedIndex: >= 0 } list && list.SelectedIndex < slots.Length)
                choose(slots[list.SelectedIndex]);
        }, handledEventsToo: true);
        // Fluent 的 ColorView 模板有固定宽度，等比缩放整个面板，保留两侧色块和命中区域。
        var view = new Viewbox { Child = picker, Width = 168 };
        var clear = new Button { Content = Strings.Get("SetGeneral_Clear"), HorizontalAlignment = HorizontalAlignment.Stretch };
        clear.Click += (_, _) => choose(palette[0]);
        return new StackPanel { Spacing = 4, Children = { view, clear } };
    }

    private static Button ColorButton(OutputRulePaletteChoice choice, string label)
    {
        var button = new Button
        {
            Width = 26, Height = 24, Padding = new(3), Margin = new(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = choice.HasSwatch ? new Border { Background = choice.Swatch } : new TextBlock { Text = "∅", HorizontalAlignment = HorizontalAlignment.Center }
        };
        button.Bind(BorderBrushProperty, new DynamicResourceExtension("VelaBorderSecondary"));
        button.BorderThickness = new(1);
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
        return button;
    }

    private void Error(Exception ex)
    {
        Log.LogWarning(ex, "Could not read or save a word color");
        _message.Text = Strings.Get("Workbench_ColorError");
        _message.IsVisible = true;
    }
}
