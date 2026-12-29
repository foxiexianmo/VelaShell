using Avalonia.Input;
using Avalonia.Threading;
using VelaShell.Core.Resources;
using VelaShell.Terminal;
using VelaShell.Terminal.Rendering;
using VelaShell.ViewModels;

namespace VelaShell.Views;

/// <summary>工作区唯一的查找栏。只在显式调用查找时聚焦，自动切换终端只更新搜索范围。</summary>
public partial class TerminalSearchView : DockToolView
{
    private VelaTerminalControl? _termControl;
    private IReadOnlyList<BufferSearchHit> _searchHits = [];
    private int _searchIndex = -1;
    private bool _focusRequested;

    /// <summary>初始化终端查找工具。</summary>
    public TerminalSearchView()
    {
        InitializeComponent();
        DataContext = null;
        SearchBox.Loaded += (_, _) => TryFocusSearch();
        SearchBox.TextChanged += (_, _) =>
        {
            if (_termControl is not null) ScheduleSearch();
        };
        SearchNext.Click += (_, _) => MoveHit(+1);
        SearchPrev.Click += (_, _) => MoveHit(-1);
        SearchClose.Click += (_, _) => RequestClose();
        SearchBox.KeyDown += OnSearchBoxKeyDown;
        Closed += (_, _) => Bind(null);
    }

    internal void Bind(TerminalTabViewModel? tab)
    {
        _focusRequested = false;
        _searchDebounce?.Stop();
        _termControl?.ClearSearchHighlights();
        _searchHits = [];
        _searchIndex = -1;
        SearchBox.Text = string.Empty;
        SearchCount.Text = string.Empty;
        _termControl = tab is { IsConnected: true } ? tab.TerminalEmulator.Control as VelaTerminalControl : null;
        IsEnabled = _termControl is not null;
    }

    internal void FocusSearch()
    {
        if (!IsEnabled) return;
        _focusRequested = true;
        Dispatcher.UIThread.Post(TryFocusSearch, DispatcherPriority.Background);
    }

    private void TryFocusSearch()
    {
        if (!_focusRequested || !IsEffectivelyVisible || !SearchBox.Focus()) return;
        _focusRequested = false;
        SearchBox.SelectAll();
    }

    /// <summary>
    /// 搜索防抖间隔。<see cref="RunSearch" /> 要在 UI 线程上扫过整个缓冲区(回滚 + 屏幕,
    /// 默认上限 1 万行);逐键直跑会让长会话下搜索框自己打字都发卡。取 150ms:低于连续
    /// 击键的间隔,又短到松手即出结果。
    /// </summary>
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(150);

    private DispatcherTimer? _searchDebounce;

    /// <summary>把一次搜索排进防抖窗口;窗口内的后续击键只是把它往后推。</summary>
    private void ScheduleSearch()
    {
        if (_searchDebounce is null)
        {
            _searchDebounce = new(SearchDebounce, DispatcherPriority.Input, (_, _) => RunSearch());
        }
        else
        {
            _searchDebounce.Stop(); // 重启计时 = 推迟到最后一次击键之后。
        }
        _searchDebounce.Start();
    }

    /// <summary>
    /// 立即跑掉待处理的防抖搜索。Enter(下一处)/Esc 之类需要"此刻的结果"的动作先调它,
    /// 否则会拿着上一次击键前的命中集做导航。
    /// </summary>
    private void FlushPendingSearch()
    {
        if (_searchDebounce is { IsEnabled: true })
        {
            _searchDebounce.Stop();
            RunSearch();
        }
    }

    private void RunSearch()
    {
        _searchDebounce?.Stop(); // 直接调用(打开搜索栏)时也要吃掉待处理的那一次。
        if (_termControl is null)
        {
            return;
        }
        string query = SearchBox.Text ?? string.Empty;
        _searchHits = _termControl.SearchBuffer(query);
        _searchIndex = _searchHits.Count > 0 ? 0 : -1;
        ShowCurrentHit();
    }

    private void MoveHit(int delta)
    {
        FlushPendingSearch(); // 导航必须基于当前输入的命中集,不能用防抖窗口前的旧结果。
        if (_searchHits.Count == 0)
        {
            return;
        }
        _searchIndex =
            (((_searchIndex + delta) % _searchHits.Count) + _searchHits.Count) % _searchHits.Count;
        ShowCurrentHit();
    }

    private void ShowCurrentHit()
    {
        SearchCount.Text =
            _searchHits.Count == 0
                ? string.IsNullOrEmpty(SearchBox.Text)
                    ? ""
                    : Strings.Get("Term_NoMatches")
                : $"{_searchIndex + 1}/{_searchHits.Count}";

        // 所有命中项均保持高亮;当前项以 accent 着色(§5.3)。
        _termControl?.SetSearchHighlights(_searchHits, _searchIndex);
        if (_searchIndex >= 0 && _termControl is not null)
        {
            _termControl.ShowHit(_searchHits[_searchIndex]);
        }
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            MoveHit(e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) ? -1 : +1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RequestClose();
            e.Handled = true;
        }
    }
}
