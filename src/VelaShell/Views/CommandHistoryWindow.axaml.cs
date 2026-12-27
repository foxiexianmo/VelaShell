using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelaShell.Core.Resources;
using VelaShell.ViewModels;
using FireAndForget = VelaShell.Services.FireAndForget;

namespace VelaShell.Views;

/// <summary>
/// 命令历史窗口:搜索、筛选全局命令历史,复制一条或插入到当前终端(不回车),清空全部(先确认)。
/// </summary>
public partial class CommandHistoryWindow : DockToolView
{
    /// <summary>打开时聚焦历史搜索框。</summary>
    public CommandHistoryWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => SearchBox.Focus();
        SizeChanged += (_, _) => FitLayout();
        // TreeViewItem 自己会消费 Enter。先处理命令和分组，保证一次按键只插入一次。
        HistoryTree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
        SearchBox.TextChanged += (_, _) => ResetScroll();
        ScopeBox.SelectionChanged += (_, _) => ResetScroll();
        FailedOnly.IsCheckedChanged += (_, _) => ResetScroll();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty && HistoryTable is not null) FitLayout();
    }

    private void FitLayout()
    {
        double width = Bounds.Width;
        // 图标和间距占固定宽度，文字留量随字号调整。极窄时仅滚动筛选区，操作按钮始终在最右侧。
        Toolbar.Classes.Set("compact", width < 300 + FontSize * 47);
        Toolbar.Classes.Set("narrow", width < 290 + FontSize * 26);
        bool scroll = width < 280 + FontSize * 13;
        SearchBox.MaxWidth = scroll ? 120 : double.PositiveInfinity;
        ToolbarScroll.HorizontalScrollBarVisibility = scroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;

        // 表头与命令行一起横向滚动，避免窄窗和大字号组合把命令压成单个字符。
        double minimum = Math.Ceiling(34 * FontSize);
        bool overflow = width < minimum;
        HistoryTable.Width = overflow ? minimum : double.NaN;
        TableScroll.HorizontalScrollBarVisibility = overflow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }

    private void ResetScroll()
    {
        TableScroll.Offset = default;
        if (HistoryTree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
            scroll.Offset = default;
    }

    private CommandHistoryViewModel? ViewModel => DataContext as CommandHistoryViewModel;

    private void OnInsertClick(object? sender, RoutedEventArgs e) => ViewModel?.InsertSelected();

    private void OnCopyClick(object? sender, RoutedEventArgs e) => FireAndForget.Run(CopySelectedAsync);

    private async Task CopySelectedAsync()
    {
        if (ViewModel is not { SelectedRow: { } row } viewModel)
        {
            return;
        }
        IClipboard? clipboard = Host.Clipboard;
        if (clipboard is null)
        {
            return;
        }
        await clipboard.SetTextAsync(row.Command);
        viewModel.NoteCopied();
    }

    private void OnClearClick(object? sender, RoutedEventArgs e) => FireAndForget.Run(async () =>
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }
        bool confirmed = await MessageDialog.ConfirmAsync(
            Host,
            Strings.Get("CommandHistory_ClearTitle"),
            Strings.Get("CommandHistory_ClearMessage"),
            confirmText: Strings.Get("CommandHistory_ClearAll"),
            cancelText: Strings.Get("Cancel"),
            kind: MessageDialogKind.Warning,
            danger: true);
        if (confirmed)
        {
            await viewModel.ClearAllAsync();
        }
    });

    private void OnGroupTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: CommandHistoryGroupViewModel group } && ViewModel is { } vm)
        {
            vm.SelectedNode = group;
            group.IsExpanded = !group.IsExpanded;
            e.Handled = true;
        }
    }

    // 首次单击已经切换了展开状态，阻止 TreeViewItem 再次切换。
    private void OnGroupDoubleTapped(object? sender, TappedEventArgs e) => e.Handled = true;

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        // 只接受实际命中的子项，空白处和组标题不复用上一次的选择。
        if (sender is Control { DataContext: CommandHistoryRowViewModel row } && ViewModel is { } vm)
        {
            vm.SelectedRow = row;
            vm.InsertSelected();
            e.Handled = true;
        }
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ViewModel is not { } vm) return;
        if (vm.SelectedNode is CommandHistoryGroupViewModel group)
            group.IsExpanded = !group.IsExpanded;
        else
            vm.InsertSelected();
        e.Handled = true;
    }

    /// <summary>搜索框里按 ↓ 进入第一组的第一条，回车插入所选命令或首条匹配。</summary>
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.Enter) || ViewModel is not { Groups.Count: > 0 } vm) return;

        var group = vm.Groups[0];
        if (e.Key == Key.Down || vm.SelectedRow is null)
        {
            group.IsExpanded = true;
            vm.SelectedRow = group.Children[0];
        }
        if (e.Key == Key.Enter)
        {
            vm.InsertSelected();
        }
        else
        {
            // 展开后等虚拟化面板生成容器再交出键盘焦点。
            HistoryTree.ScrollIntoView(group);
            Dispatcher.UIThread.Post(() =>
            {
                if (HistoryTree.ContainerFromItem(group) is not TreeViewItem parent ||
                    vm.SelectedRow is not { } row) return;
                parent.ScrollIntoView(row);
                parent.ContainerFromItem(row)?.Focus();
            }, DispatcherPriority.Loaded);
        }
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RequestClose();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    /// <inheritdoc />
    private protected override void OnClosed(EventArgs e)
    {
        ViewModel?.Dispose();
        base.OnClosed(e);
    }
}
