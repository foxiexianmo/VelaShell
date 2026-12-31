using ReactiveUI;
using ReactiveUI.Primitives;
using VelaShell.Core.Data;

namespace VelaShell.Presentation.ViewModels;

/// <summary>主窗口共享的会话树、快捷命令、最近连接与通知状态。</summary>
public sealed class SidebarViewModel(
    IRecentConnectionService? recentConnectionService = null,
    QuickCommandRunnerViewModel? quickCommands = null
) : ReactiveObject
{
    /// <summary>最近连接列表的子视图模型。</summary>
    public RecentConnectionsViewModel RecentConnections { get; } = new(recentConnectionService);

    /// <summary>快捷代码片段运行区域;无应用数据存储时为 null。</summary>
    public QuickCommandRunnerViewModel? QuickCommands { get; } = quickCommands;

    /// <summary>当前会话树视图模型,未加载时为 null。</summary>
    public SessionTreeViewModel? SessionTree
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// 消息中心的未读条数(底部栏铃铛角标);0 表示不显示角标。
    /// 由宿主在 <see cref="Core.Notifications.INotificationCenter" /> 变化时推过来 ——
    /// 侧边栏只负责显示这个数字,不关心它从哪来。
    /// </summary>
    public int NotificationUnreadCount
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasUnreadNotifications));
        }
    }

    /// <summary>是否有未读消息(控制角标显隐)。</summary>
    public bool HasUnreadNotifications => NotificationUnreadCount > 0;

    /// <summary>
    /// 底部栏显示的当前身份:活动会话的 <c>用户名@主机</c>,本地终端为本机用户名,
    /// 无活动标签时为 null(整行隐藏)。由宿主在切换活动标签时推过来 ——
    /// 侧边栏不认识会话模型,只负责显示这个字符串。
    /// </summary>
    public string? ActiveIdentity
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasActiveIdentity));
        }
    }

    /// <summary>是否有可显示的身份(控制底部那一行的显隐)。</summary>
    public bool HasActiveIdentity => !string.IsNullOrEmpty(ActiveIdentity);

    /// <summary>用户点击底部栏铃铛,请求打开消息中心。</summary>
    public event EventHandler? NotificationsRequested;

    /// <summary>打开消息中心的命令(底部栏铃铛)。</summary>
    public ReactiveCommand<RxVoid, RxVoid> NotificationsCommand =>
        field ??= ReactiveCommand.Create(() => NotificationsRequested?.Invoke(this, EventArgs.Empty));
}
