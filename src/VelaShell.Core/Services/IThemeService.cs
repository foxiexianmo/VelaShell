namespace VelaShell.Core.Services;

/// <summary>
/// 系统是否偏好暗色。由 UI 层实现(Avalonia 的 <c>ActualThemeVariant</c>)——
/// Core 与 Infrastructure 都不引用 Avalonia,而“跟随系统”落到哪一套主题只有它知道。
/// </summary>
public delegate bool SystemDarkModeProbe();

/// <summary>主题服务:管理当前主题(明/暗等)与强调色覆盖,并在变化时通知订阅方。</summary>
public interface IThemeService
{
    /// <summary>当前生效的主题名称。</summary>
    string CurrentTheme { get; }

    /// <summary>
    /// 用户自定义的强调色覆盖,为十六进制字符串(如 "#00D4AA");为 null 时使用主题的默认强调色。
    /// </summary>
    string? AccentColor { get; }

    /// <summary>切换到指定名称的主题;立即应用,无需重启。</summary>
    void SetTheme(string themeName);

    /// <summary>主题变更时触发,参数为新的主题名称。</summary>
    event Action<string>? ThemeChanged;

    /// <summary>设置(或在为 null/空时清除)强调色覆盖;实时生效,无需重启。</summary>
    void SetAccent(string? hexColor);

    /// <summary>强调色覆盖变更时触发;参数为十六进制颜色,或为 null 表示默认。</summary>
    event Action<string?>? AccentChanged;

    /// <summary>
    /// 生效的主题资源变化时触发，包括主题、系统明暗、强调色、界面字号和对话框按钮顺序。
    /// <para>
    /// <see cref="ThemeChanged" /> 只覆盖主题 id 的变化。需要重新采集资源的订阅者
    /// （插件令牌快照、一次性取色的缓存）监听此事件。
    /// </para>
    /// <para>触发时机在 <see cref="ThemeChanged" /> / <see cref="AccentChanged" /> **之后**:
    /// 宿主对那两个事件的处理器会把新令牌贴到应用资源上,先后颠倒的话订阅方取到的还是旧色。</para>
    /// </summary>
    event Action? EffectiveThemeChanged;

    /// <summary>
    /// 主题 id 未变而界面资源已更新时由宿主调用，让隔离插件重新获取令牌快照。
    /// 只触发 <see cref="EffectiveThemeChanged" />,不触发 <see cref="ThemeChanged" />
    /// (后者的语义是“用户换了主题”,这里没有)。
    /// </summary>
    void NotifyResourcesChanged();
}
