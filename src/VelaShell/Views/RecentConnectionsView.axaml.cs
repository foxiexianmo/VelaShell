using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ReactiveUI.Primitives;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Presentation.ViewModels;
using FireAndForget = VelaShell.Services.FireAndForget;

namespace VelaShell.Views;

/// <summary>最近连接工具，保留刷新、清除和双击连接操作。</summary>
public partial class RecentConnectionsView : UserControl
{
    /// <summary>创建最近连接列表。</summary>
    public RecentConnectionsView() => InitializeComponent();

    /// <summary>请求重新连接。</summary>
    public event EventHandler<RecentConnectionEntry>? RecentConnectRequested;

    private void RecentConnection_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: RecentConnectionItemViewModel item })
        {
            RecentConnectRequested?.Invoke(this, item.Entry);
        }
    }

    /// <summary>
    /// 清除最近连接是破坏性操作(整段连接历史不可恢复):先确认再执行
    /// (设置审计 §12 破坏性操作需确认,与常规设置页的“清除历史记录”同一处置)。
    /// </summary>
    private void ClearRecentConnections_Click(object? sender, RoutedEventArgs e) => FireAndForget.Run(async () =>
    {
        if (DataContext is not SidebarViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        bool confirmed = await MessageDialog.ConfirmAsync(owner,
            Strings.Get("Sidebar_ClearRecent"),
            Strings.Get("Sidebar_ClearRecentConfirm"),
            danger: true);
        if (confirmed)
        {
            viewModel.RecentConnections.ClearCommand.Execute().Subscribe();
        }
    });
}
