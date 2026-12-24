using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
        var choices = new Grid { ColumnDefinitions = new("*,*,*,*"), RowDefinitions = new("Auto,Auto,Auto,Auto,Auto") };
        var flyout = new Flyout { Content = choices };
        var trigger = ColorButton(_model.Palette.FirstOrDefault(c => c.Index == selected) ?? _model.Palette[0], label);
        trigger.Flyout = flyout;
        foreach (var color in _model.Palette)
        {
            Button button = ColorButton(color, color.Name);
            if (color.Index is { } index)
            {
                Grid.SetRow(button, index / 4);
                Grid.SetColumn(button, index % 4);
            }
            else
            {
                Grid.SetRow(button, 4);
                Grid.SetColumnSpan(button, 4);
                button.Width = double.NaN;
                button.Content = color.Name;
            }
            button.Click += (_, _) => FireAndForget.Run(async () =>
            {
                flyout.Hide();
                try
                {
                    bool changed = await _model.ChangeAsync(profile, rule.Id, foreground, color.Index);
                    Refresh();
                    if (!changed) Log.LogInformation("The selected output rule is no longer available");
                }
                catch (Exception ex) { Error(ex); }
            });
            choices.Children.Add(button);
        }
        return trigger;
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
