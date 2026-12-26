using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging;
using VelaShell.Core.Logging;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.ViewModels;

namespace VelaShell.Views;

internal sealed partial class WordColorsView : UserControl
{
    private sealed record Row(WordColorConnection Group, OutputRule? Rule = null);

    private static readonly ILogger Log = AppLog.For("WordColors");
    private readonly WordColorsViewModel _model;
    private List<WordColorConnection> _profiles = [];
    private (Guid Group, Guid Rule)? _pendingSelection;
    private int _version;
    internal ContextMenu? RowMenu { get; private set; }
    internal Flyout? Editor { get; private set; }

    internal WordColorsView(WordColorsViewModel model)
    {
        _model = model;
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            _model.HighlightSaved += Reveal;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _version++;
            _pendingSelection = null;
            _model.HighlightSaved -= Reveal;
            RowMenu?.Close();
            Editor?.Hide();
        };
    }

    private void Reveal(Guid group, Guid rule)
    {
        // 设置保存通知也会触发刷新。只有最后完成的有效刷新才消费待选中的规则。
        _pendingSelection = (group, rule);
        Refresh();
    }

    internal void Refresh() => FireAndForget.Run(async () =>
    {
        int version = ++_version;
        try
        {
            var profiles = await _model.LoadAsync();
            if (version != _version) return;
            _profiles = profiles;
            var expanded = Connections.Items.OfType<TreeViewItem>().Where(i => i.IsExpanded)
                .Select(i => ((Row)i.Tag!).Group.Id).ToHashSet();
            var selected = (Connections.SelectedItem as TreeViewItem)?.Tag as Row;
            var selectGroup = _pendingSelection?.Group ?? selected?.Group.Id;
            var selectRule = _pendingSelection?.Rule ?? selected?.Rule?.Id;
            if (_pendingSelection is { } target) expanded.Add(target.Group);
            _pendingSelection = null;
            Connections.Items.Clear();
            TreeViewItem? selection = null;
            foreach (var profile in profiles.Where(p => p.Rules.Count > 0))
            {
                var group = new TreeViewItem { Header = Label(profile.Title), Tag = new Row(profile) };
                if (profile.Id == selectGroup) selection = group;
                foreach (var rule in profile.Rules)
                {
                    var data = new Row(profile, rule);
                    var line = new DockPanel();
                    var pickers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                    pickers.Children.Add(Swatch(data, true));
                    pickers.Children.Add(Swatch(data, false));
                    DockPanel.SetDock(pickers, Avalonia.Controls.Dock.Right);
                    line.Children.Add(pickers);
                    var label = Label(string.IsNullOrWhiteSpace(rule.Name) ? rule.Pattern : rule.Name);
                    label.Opacity = rule.Enabled ? 1 : .6;
                    ToolTip.SetTip(label, TextColorDraft.IsLiteral(rule) ? rule.Name : rule.Pattern);
                    line.Children.Add(label);
                    var leaf = new TreeViewItem { Header = line, Tag = data, Classes = { "rule" } };
                    group.Items.Add(leaf);
                    if (profile.Id == selectGroup && rule.Id == selectRule) selection = leaf;
                }
                group.IsExpanded = expanded.Contains(profile.Id);
                Connections.Items.Add(group);
            }
            Connections.SelectedItem = selection;
            if (selection is not null && selectRule.HasValue && selection.IsEffectivelyVisible)
                selection.BringIntoView();
            Message.IsVisible = Connections.Items.Count == 0;
            Message.Text = profiles.Count == 0 ? Strings.Get("Workbench_EmptyConnections") : Strings.Get("Workbench_EmptyColors");
        }
        catch (Exception ex) { if (version == _version) Error(ex); }
    });

    private static TextBlock Label(string text)
    {
        var label = new TextBlock
        {
            Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new(0, 0, 8, 0)
        };
        ToolTip.SetTip(label, text);
        return label;
    }

    private Button Swatch(Row row, bool foreground)
    {
        int? index = foreground ? row.Rule!.Foreground : row.Rule!.Background;
        var color = _model.Palette.FirstOrDefault(c => c.Index == index) ?? _model.Palette[0];
        string label = foreground ? Strings.Get("OutRule_Foreground") : Strings.Get("OutRule_Background");
        var button = new Button
        {
            Classes = { "toolbar-btn" }, Width = 26, Height = 24, Padding = new(3), BorderThickness = new(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = color.HasSwatch ? new Border { Background = color.Swatch }
                : new TextBlock { Text = "∅", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        button.Bind(BorderBrushProperty, new DynamicResourceExtension("VelaBorderSecondary"));
        ToolTip.SetTip(button, label + " · " + color.Name);
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) =>
        {
            Connections.SelectedItem = button.GetVisualAncestors().OfType<TreeViewItem>().First();
            OpenEditor(row.Group, row.Rule);
        };
        return button;
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var item = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault();
        var row = item?.Tag as Row;
        Connections.SelectedItem = item;
        var actions = new List<MenuItem>();
        if (row?.Rule is { } rule)
            actions.Add(ActionItem(Strings.Get("TextColor_Edit"), () => OpenEditor(row.Group, rule)));
        var add = ActionItem(Strings.Get("TextColor_Add"), () => OpenEditor(row?.Group, null));
        add.IsEnabled = _profiles.Count > 0;
        actions.Add(add);
        if (row is not null)
        {
            var remove = ActionItem(Strings.Delete, () => FireAndForget.Run(() => DeleteAsync(row)));
            remove.Classes.Add("danger");
            remove.Bind(ForegroundProperty, this.GetResourceObservable("VelaError"));
            actions.Insert(1, remove);
        }
        RowMenu?.Close();
        RowMenu = new ContextMenu { ItemsSource = actions };
        RowMenu.Open((Control?)item ?? this);
        e.Handled = true;

        static MenuItem ActionItem(string label, Action action)
        {
            var result = new MenuItem { Header = label };
            result.Click += (_, _) => Dispatcher.UIThread.Post(action);
            return result;
        }
    }

    private void OpenEditor(WordColorConnection? group, OutputRule? rule)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        Editor?.Hide();
        var draft = rule is null ? new TextColorDraft(group?.Id, null, string.Empty, null, null)
            : TextColorDraft.Edit(group!.Id, rule);
        string caption = Strings.Get("Workbench_Words");
        if (group is not null) caption += " · " + group.Title;
        var editor = TextColorEditor.Create(_model, draft, _model.Palette, caption,
            () => TopLevel.GetTopLevel(this) == owner && owner.DataContext is not MainWindowViewModel { IsLockScreenVisible: true },
            group is null ? _profiles : null);
        Editor = editor;
        editor.Closed += (_, _) => { if (Editor == editor) Editor = null; };
        editor.ShowAt(this);
    }

    private async Task DeleteAsync(Row row)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            if (row.Rule is null)
            {
                bool confirmed = await MessageDialog.ConfirmAsync(owner, Strings.ConfirmDeleteTitle,
                    Strings.Format("TextColor_DeleteAll", row.Group.Title, row.Group.Rules.Count),
                    Strings.Delete, kind: MessageDialogKind.Warning, danger: true);
                if (!confirmed || TopLevel.GetTopLevel(this) != owner) return;
            }
            var error = await _model.DeleteAsync(row.Group, row.Rule);
            if (error is null) Refresh();
            else { Message.Text = error; Message.IsVisible = true; }
        }
        catch (Exception ex) { Error(ex); }
    }

    private void Error(Exception ex)
    {
        Log.LogWarning(ex, "Could not read or save a text color");
        Message.Text = Strings.Get("Workbench_ColorError");
        Message.IsVisible = true;
    }
}
