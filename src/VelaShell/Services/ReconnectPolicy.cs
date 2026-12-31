namespace VelaShell.Services;

/// <summary>
/// 一条断掉的会话该不该自动重连、以及第几次该等多久。
/// </summary>
/// <remarks>
/// <para>
/// 从 <c>MainWindowViewModel</c> 拆出来的一簇(Q-01)。判定原先散在两处 ——
/// 掉线后的排程与"睡眠唤醒/网络恢复"后的批量重连各写一份,而两份的条件必须一致:
/// 少一个条件就会出现"手动断开的标签自己又连上了"这种明确违背用户意图的行为。
/// </para>
/// <para>
/// 只做判断,不排程:定时器、倒计时提示与真正的重连动作都留在视图模型里。
/// </para>
/// </remarks>
public static class ReconnectPolicy
{
    /// <summary>
    /// 这条会话是否符合自动重连的条件。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><b>用户自己点了断开的不碰</b> —— 那是明确的意图,自动连回去等于跟用户较劲。</item>
    /// <item><b>远端 shell 自己退出的不碰</b> —— 在远端敲 <c>exit</c> / <c>logout</c>
    /// 与点断开按钮是同一个意图,只是入口不同。漏掉这一条的后果是用户
    /// **退不掉**:exit 之后标签自己又连上了(#383)。</item>
    /// <item><b>本地终端不自动重开</b> —— shell 退出(<c>exit</c>)是用户意图,
    /// 自动拉起会没完没了。</item>
    /// <item><b>上一次重连败在主机指纹上的不碰</b> —— 再试多少次结果都一样,
    /// 自动重连时又不弹窗问人(<c>ConnectionInfo.IsAutomaticReconnect</c>);等用户手动重连、在弹窗里核对。</item>
    /// <item><b>认证需要人工处理的不碰</b> —— 授权被拒或需要浏览器验证时暂停后台尝试;
    /// 用户显式重连仍可尝试当前服务端策略,只有成功挂载传输才解除暂停。
    /// 认证途中连接被重置、没等到验证链接就超时这类失败不算(见 <c>VelaSshTailscaleAuthenticationException.RequiresUserAction</c>),
    /// 与别的认证方式一样照常定时重试。</item>
    /// </list>
    /// <para>
    /// 反过来,只有"没人要它结束"的断开才该救:掉线、超时、服务端崩溃。
    /// </para>
    /// </remarks>
    /// <param name="autoReconnectEnabled">设置里的自动重连开关。</param>
    /// <param name="isDisconnected">当前是否处于断开状态。</param>
    /// <param name="userRequestedDisconnect">是不是用户主动断开的。</param>
    /// <param name="isLocalShell">是不是本地终端。</param>
    /// <param name="remoteShellExited">远端 shell 是不是自己正常退出的。</param>
    /// <param name="hostKeyRejected">上一次重连是不是败在主机指纹上。</param>
    /// <param name="authenticationRequiresUserAction">认证是否需要用户手动处理。</param>
    /// <returns>符合条件时为 true。</returns>
    public static bool ShouldReconnect(
        bool autoReconnectEnabled,
        bool isDisconnected,
        bool userRequestedDisconnect,
        bool isLocalShell,
        bool remoteShellExited,
        bool hostKeyRejected,
        bool authenticationRequiresUserAction) =>
        autoReconnectEnabled
        && isDisconnected
        && !userRequestedDisconnect
        && !isLocalShell
        && !remoteShellExited
        && !hostKeyRejected
        && !authenticationRequiresUserAction;

    /// <summary>
    /// 代理设置刚被改过,这条会话该不该被自动重连一次。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 与 <see cref="ShouldReconnect" /> 的差别只在入口:那条救的是"连上过又掉了",
    /// 这条救的是"**上一次连接尝试失败了**,失败覆盖层还停在那儿" —— 用户改代理多半正是
    /// 因为刚才连不上,不该逼他改完设置再手动点一次「重新连接」。也因此不看
    /// AutoReconnect 开关:这是用户刚刚做出的动作,不是后台自动行为。
    /// </para>
    /// <para>
    /// ⚠️ 判据是 <paramref name="hasConnectionError" />,不是某个 <c>Error</c> 状态。
    /// 终端标签**没有** <c>SessionStatus.Error</c> 这一态:<c>MarkConnectionFailed</c> 写的是
    /// <c>Disconnected</c> + <c>ConnectionError</c>,覆盖层
    /// (<c>ShowDisconnectedOverlay</c> / <c>DisconnectOverlayTitle</c>)认的也是后者 ——
    /// 「连接失败」与「连接已断开」这两句话的区别就在 <c>ConnectionError</c> 有没有值。
    /// 按状态枚举判会一个标签都选不中,那正是这条策略第一版的毛病(#464)。
    /// </para>
    /// <para>
    /// 用户主动断开、远端 exit、本地终端一律不碰,理由同 <see cref="ShouldReconnect" />。
    /// 认证暂停同样保留:改代理不等于用户已完成当前 SSH 认证跳要求的验证。
    /// 暂停只属于当前标签,不是服务器 accept/check 模式或批准状态的缓存。
    /// </para>
    /// </remarks>
    /// <param name="isDisconnected">当前是否处于断开状态。</param>
    /// <param name="hasConnectionError">覆盖层上是否停着一条失败原因(即显示为「连接失败」)。</param>
    /// <param name="userRequestedDisconnect">是不是用户主动断开的。</param>
    /// <param name="isLocalShell">是不是本地终端(不看代理设置)。</param>
    /// <param name="remoteShellExited">远端 shell 是不是自己正常退出的。</param>
    /// <param name="authenticationRequiresUserAction">认证是否需要用户手动处理。</param>
    /// <returns>符合条件时为 true。</returns>
    public static bool ShouldReconnectAfterProxyChange(
        bool isDisconnected,
        bool hasConnectionError,
        bool userRequestedDisconnect,
        bool isLocalShell,
        bool remoteShellExited,
        bool authenticationRequiresUserAction) =>
        isDisconnected
        && hasConnectionError
        && !userRequestedDisconnect
        && !isLocalShell
        && !remoteShellExited
        && !authenticationRequiresUserAction;

    /// <summary>
    /// 还能不能再试一次。
    /// </summary>
    /// <param name="attemptsSoFar">已经试过几次。</param>
    /// <param name="configuredMaxRetries">设置里的最大重试次数。</param>
    /// <returns>还有额度时为 true。</returns>
    /// <remarks>
    /// 上限至少为 1:配置里写 0 的话一次都不试,而那多半是手改配置写坏了而不是本意 ——
    /// 「开着自动重连、又一次都不试」不是一个说得通的组合。
    /// </remarks>
    public static bool HasAttemptsLeft(int attemptsSoFar, int configuredMaxRetries) =>
        attemptsSoFar < Math.Max(1, configuredMaxRetries);

    /// <summary>
    /// 终端自动重连的固定间隔(秒)。
    /// </summary>
    public static int IntervalSeconds(int configuredSeconds) => Math.Clamp(configuredSeconds, 1, 300);
}

/// <summary>
/// 一轮断线只建一个时间窗。首次立即调度，后续对齐固定节拍，握手耗时也计入总时长。
/// 慢握手跨过的时点直接跳过，不并发拨号，也不在网络恢复后集中补发。
/// </summary>
internal sealed class ReconnectWindow(long start, int seconds, int limit)
{
    private readonly long _interval = ReconnectPolicy.IntervalSeconds(seconds) * 1000L;
    public int Limit { get; } = Math.Clamp(limit, 1, 100);
    public long Remaining(long now) => Math.Max(0, start + Limit * _interval - now);

    public long? Delay(long now, int attempts)
    {
        if (!ReconnectPolicy.HasAttemptsLeft(attempts, Limit)) return null;
        long slot = Math.Max(attempts, (now - start + _interval - 1) / _interval);
        return slot < Limit ? start + slot * _interval - now : null;
    }
}
