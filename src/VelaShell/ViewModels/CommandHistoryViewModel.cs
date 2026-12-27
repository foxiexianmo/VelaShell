using System.Globalization;
using ReactiveUI;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Services;

namespace VelaShell.ViewModels;

/// <summary>命令历史窗口里的一行(包着一条 <see cref="GlobalCommandHistoryEntry" />;格式化只在绑定取值时做)。</summary>
/// <param name="entry">历史条目。</param>
public sealed class CommandHistoryRowViewModel(GlobalCommandHistoryEntry entry)
{
    /// <summary>底下的条目。</summary>
    public GlobalCommandHistoryEntry Entry { get; } = entry;

    /// <summary>提交时刻(本地时间)。</summary>
    public string Time => Entry.SubmittedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>主机。</summary>
    public string Host => Entry.Host;

    /// <summary>工作目录;未知时为空。</summary>
    public string Directory => Entry.WorkingDirectory ?? string.Empty;

    /// <summary>命令行。</summary>
    public string Command => Entry.Command;

    /// <summary>退出码;未知时为「—」。</summary>
    public string ExitCode => Entry.ExitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "—";

    /// <summary>退出码已知且非 0(用错误色显示)。</summary>
    public bool IsFailure => Entry.IsFailure;

    /// <summary>耗时;未知时为空。</summary>
    public string Duration => Entry.DurationMs is { } ms ? SshConnectionInfoViewModel.Duration(TimeSpan.FromMilliseconds(ms)) : string.Empty;
}

/// <summary>按保存连接区分远端，同一类型的本地终端共用历史。</summary>
internal readonly record struct CommandHistorySource(Guid? ProfileId, string? Shell)
{
    internal static CommandHistorySource From(Guid? id, string host) => new(id, id is null ? host : null);
}

/// <summary>命令历史的一组。只把筛选后的记录交给树，折叠不改变统计数量。</summary>
public sealed class CommandHistoryGroupViewModel : ReactiveObject
{
    internal CommandHistoryGroupViewModel(CommandHistorySource source, string? name, string host)
    {
        Source = source;
        Title = string.IsNullOrWhiteSpace(name) || name == host ? host : $"{name} · {host}";
    }

    internal CommandHistorySource Source { get; }
    /// <summary>连接名与提交命令时的主机，或本地 Shell 名。</summary>
    public string Title { get; }
    /// <summary>该连接筛选后的历史命令。</summary>
    public List<CommandHistoryRowViewModel> Children { get; } = [];
    /// <summary>用户展开或折叠组后的状态。</summary>
    public bool IsExpanded
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }
}

/// <summary>
/// 命令历史窗口(命令面板「命令历史」/ 全局快捷键):搜索、按主机与成败筛选全局命令历史,复制或插入到当前终端。
/// </summary>
/// <remarks>
/// <para>
/// 搜索不区分大小写，每个词须命中命令、连接名、主机或目录。各组内最新的命令在前。
/// </para>
/// <para>
/// 历史变了(新命令、补上退出码)就当场重筛,选中的那一行按序号保住。窗口关掉时调 <see cref="Dispose" /> 退订。
/// 全部成员在 UI 线程访问(与 <see cref="GlobalCommandHistoryService" /> 同一条线程契约)。
/// </para>
/// </remarks>
public sealed class CommandHistoryViewModel : ReactiveObject, IDisposable
{
    /// <summary>主机筛选:全部主机。</summary>
    public const int ScopeAllHosts = 0;

    /// <summary>主机筛选:只看当前会话的主机。</summary>
    public const int ScopeCurrentHost = 1;

    private readonly GlobalCommandHistoryService _history;
    private readonly Func<CommandOrigin?> _currentSession;
    private readonly Func<string, bool> _insert;
    private readonly Func<IReadOnlyCollection<SessionProfile>>? _profiles;
    private Dictionary<CommandHistorySource, bool> _expansion = [];
    private bool _filtering;
    private bool _disposed;

    /// <summary>构造。</summary>
    /// <param name="history">全局命令历史。</param>
    /// <param name="currentSession">当前会话的来源(没有活动终端时返回 null),「当前主机」筛选用。</param>
    /// <param name="insert">把命令写进当前终端(不回车);写不进去返回 false。</param>
    /// <param name="profiles">资源管理器已加载的连接。已删除的配置用记录中的主机名显示。</param>
    public CommandHistoryViewModel(GlobalCommandHistoryService history, Func<CommandOrigin?> currentSession,
        Func<string, bool> insert, Func<IReadOnlyCollection<SessionProfile>>? profiles = null)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _currentSession = currentSession ?? throw new ArgumentNullException(nameof(currentSession));
        _insert = insert ?? throw new ArgumentNullException(nameof(insert));
        _profiles = profiles;
        _history.Changed += Refresh;
        Refresh();
    }

    /// <summary>搜索词(空格隔开的多个词须全部命中)。</summary>
    public string SearchText
    {
        get;
        set
        {
            if (field != value)
            {
                this.RaiseAndSetIfChanged(ref field, value);
                Refresh(filterChanged: true);
            }
        }
    } = string.Empty;

    /// <summary>主机筛选:<see cref="ScopeAllHosts" /> 或 <see cref="ScopeCurrentHost" />。</summary>
    public int ScopeIndex
    {
        get;
        set
        {
            if (field != value)
            {
                this.RaiseAndSetIfChanged(ref field, value);
                Refresh(filterChanged: true);
            }
        }
    }

    /// <summary>只看失败的(退出码已知且非 0)。</summary>
    public bool OnlyFailed
    {
        get;
        set
        {
            if (field != value)
            {
                this.RaiseAndSetIfChanged(ref field, value);
                Refresh(filterChanged: true);
            }
        }
    }

    /// <summary>筛出来的行,最新的在前。</summary>
    public IReadOnlyList<CommandHistoryRowViewModel> Rows
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    /// <summary>当前连接居首，其余按最近使用顺序排列。</summary>
    public IReadOnlyList<CommandHistoryGroupViewModel> Groups
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    /// <summary>树中选中的组或命令。</summary>
    public object? SelectedNode
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(SelectedRow));
            this.RaisePropertyChanged(nameof(HasSelection));
        }
    }

    /// <summary>只有命令子项可以复制或插入。</summary>
    public CommandHistoryRowViewModel? SelectedRow
    {
        get => SelectedNode as CommandHistoryRowViewModel;
        set
        {
            // 从搜索框或宿主直接定位命令时，也要让它的父节点可见。
            if (value is not null)
            {
                var source = CommandHistorySource.From(value.Entry.ProfileId, value.Host);
                var parent = Groups.FirstOrDefault(g => g.Source == source);
                if (parent is not null) parent.IsExpanded = true;
            }
            SelectedNode = value;
        }
    }

    /// <summary>有选中的行(复制 / 插入按钮据此启用)。</summary>
    public bool HasSelection => SelectedRow is not null;

    /// <summary>历史里有东西(「清空」据此启用)。</summary>
    public bool HasAnyHistory => _history.Entries.Count > 0;

    /// <summary>一条都没筛出来。</summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>空列表时的说明:历史本来就是空的,还是筛没了。</summary>
    public string EmptyText => Strings.Get(HasAnyHistory ? "CommandHistory_NoMatch" : "CommandHistory_Empty");

    /// <summary>工具栏状态:筛出几条 / 共几条,或者上一次操作的回执。</summary>
    public string StatusText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = string.Empty;

    /// <summary>把选中的命令写进当前终端(不回车)。没有可写的终端时在工具栏提示。</summary>
    /// <returns>写进去了为 true。</returns>
    public bool InsertSelected()
    {
        if (SelectedRow is not { } row)
        {
            return false;
        }
        bool sent = _insert(row.Command);
        StatusText = Strings.Get(sent ? "CommandHistory_Inserted" : "CommandHistory_NoTerminal");
        return sent;
    }

    /// <summary>复制之后在工具栏提示(复制本身由视图做,它拿得到剪贴板)。</summary>
    public void NoteCopied() => StatusText = Strings.Get("CommandHistory_Copied");

    /// <summary>清空全部历史(确认由视图先问过)。</summary>
    public Task ClearAllAsync() => _history.ClearAsync();

    /// <summary>按当前的搜索词与筛选重筛一遍。</summary>
    public void Refresh() => Refresh(filterChanged: false);

    private void Refresh(bool filterChanged)
    {
        if (_disposed) return;

        // 搜索或限定范围会临时展开匹配组。退出筛选时恢复用户先前的折叠状态。
        var previous = Groups.ToDictionary(g => g.Source, g => g.IsExpanded);
        if (!_filtering) _expansion = previous;
        string[] terms = SearchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _filtering = terms.Length > 0 || OnlyFailed || ScopeIndex == ScopeCurrentHost;
        CommandOrigin? current = _currentSession();
        CommandHistorySource? active = current is { } origin
            ? CommandHistorySource.From(origin.ProfileId, origin.Host) : null;
        bool scopeUnavailable = ScopeIndex == ScopeCurrentHost && active is null;
        var names = _profiles?.Invoke().ToDictionary(profile => profile.Id, profile => profile.Name);
        IReadOnlyList<GlobalCommandHistoryEntry> entries = _history.Entries;
        if (entries.Count == 0) _expansion.Clear();
        var rows = new List<CommandHistoryRowViewModel>();
        var groups = new List<CommandHistoryGroupViewModel>();
        var bySource = new Dictionary<CommandHistorySource, CommandHistoryGroupViewModel>();
        long? selected = SelectedRow?.Entry.Seq;
        CommandHistoryRowViewModel? selection = null;
        for (int i = entries.Count - 1; !scopeUnavailable && i >= 0; i--)
        {
            GlobalCommandHistoryEntry entry = entries[i];
            var source = CommandHistorySource.From(entry.ProfileId, entry.Host);
            if ((OnlyFailed && !entry.IsFailure) || (ScopeIndex == ScopeCurrentHost && source != active))
                continue;
            string? name = source.ProfileId is { } id ? names?.GetValueOrDefault(id) : null;
            if (!Matches(entry, terms, name)) continue;

            if (!bySource.TryGetValue(source, out var group))
            {
                group = new(source, name, entry.Host);
                bySource.Add(source, group);
                groups.Add(group);
            }
            var row = new CommandHistoryRowViewModel(entry);
            group.Children.Add(row);
            rows.Add(row);
            if (entry.Seq == selected) selection = row;
        }
        if (active is { } key && bySource.TryGetValue(key, out var first))
        {
            groups.Remove(first);
            groups.Insert(0, first);
        }
        foreach (var group in groups)
        {
            group.IsExpanded = _filtering
                ? filterChanged || previous.GetValueOrDefault(group.Source, true)
                : _expansion.GetValueOrDefault(group.Source, _expansion.Count == 0 && group == groups[0]);
            if (!group.IsExpanded && selection is not null && group.Children.Contains(selection))
                selection = null;
        }
        Rows = rows;
        Groups = groups;
        SelectedNode = selection;
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(HasAnyHistory));
        this.RaisePropertyChanged(nameof(EmptyText));
        StatusText = scopeUnavailable
            ? Strings.Get("CommandHistory_NoCurrentSession")
            : Strings.Format("CommandHistory_Count", rows.Count, entries.Count);
    }

    /// <summary>每个词都要在命令、连接名、主机或目录里出现(不区分大小写)。</summary>
    internal static bool Matches(GlobalCommandHistoryEntry entry, IReadOnlyList<string> terms, string? name = null)
    {
        foreach (string term in terms)
        {
            if (!entry.Command.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !(name?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                && !entry.Host.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !(entry.WorkingDirectory?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _history.Changed -= Refresh;
    }
}
