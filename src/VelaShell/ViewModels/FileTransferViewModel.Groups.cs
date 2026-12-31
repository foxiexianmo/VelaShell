using System.Collections.ObjectModel;
using System.Windows.Input;
using ReactiveUI;
using VelaShell.Core.Models;

namespace VelaShell.ViewModels;

internal readonly record struct TransferOrigin(Guid Id, string Title);

/// <summary>传输树的终端标题。筛选时的折叠操作不改变清除筛选后的状态。</summary>
public sealed class TransferGroupViewModel : ReactiveObject
{
    internal TransferGroupViewModel(Guid id, string title, Action<TransferGroupViewModel> toggle)
    {
        Id = id;
        Title = title;
        ToggleCommand = ReactiveCommand.Create(() => toggle(this));
    }

    internal Guid Id { get; }
    internal bool Expanded { get; set; } = true;
    internal bool FilterExpanded { get; set; } = true;
    /// <summary>终端或传输连接的名称。</summary>
    public string Title { get; }
    /// <summary>展开或折叠此组。</summary>
    public ICommand ToggleCommand { get; }
    /// <summary>是否显示传输明细。</summary>
    public bool IsExpanded { get; internal set => this.RaiseAndSetIfChanged(ref field, value); }
    /// <summary>是否为当前终端。</summary>
    public bool IsCurrent { get; internal set => this.RaiseAndSetIfChanged(ref field, value); }
    /// <summary>符合筛选的明细数。</summary>
    public int Count { get; internal set => this.RaiseAndSetIfChanged(ref field, value); }
}

public partial class FileTransferViewModel
{
    private readonly Dictionary<Guid, TransferGroupViewModel> _groups = [];

    /// <summary>组头和展开的明细共用原来的非虚拟列表，队列始终持有全部任务。</summary>
    public ObservableCollection<object> VisibleRows { get; } = [];

    internal Guid? ActiveTerminalId
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            RefreshRows();
        }
    }

    /// <summary>按终端名或路径查找传输。</summary>
    public string? SearchText
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); FilterChanged(); }
    }

    /// <summary>0 为全部终端，1 为当前终端。</summary>
    public int ScopeIndex
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); FilterChanged(); }
    }

    /// <summary>仅显示失败的传输。</summary>
    public bool OnlyFailed
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); FilterChanged(); }
    }

    /// <summary>筛选后无记录。</summary>
    public bool NoMatches { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    private bool Filtering => OnlyFailed || !string.IsNullOrWhiteSpace(SearchText) || ScopeIndex == 1;

    private void FilterChanged()
    {
        foreach (var group in _groups.Values) group.FilterExpanded = true;
        RefreshRows();
    }

    private void Toggle(TransferGroupViewModel group)
    {
        if (Filtering) group.FilterExpanded = !group.FilterExpanded;
        else group.Expanded = !group.Expanded;
        RefreshRows();
    }

    private TransferGroupViewModel Header(TransferOrigin origin)
    {
        if (_groups.TryGetValue(origin.Id, out var header)) return header;
        string title = string.IsNullOrWhiteSpace(origin.Title) ? origin.Id.ToString("N")[..8] : origin.Title;
        string baseTitle = title;
        for (int index = 2; _groups.Values.Any(g => g.Title == title); index++)
            title = $"{baseTitle} · {index}";
        return _groups[origin.Id] = new(origin.Id, title, Toggle);
    }

    private void RefreshRows()
    {
        string search = SearchText?.Trim() ?? string.Empty;
        bool Matches(string value) => value.Contains(search, StringComparison.OrdinalIgnoreCase);
        var rows = new List<object>();
        var present = new HashSet<Guid>();
        // Transfers 已按新到旧排列。按标签 ID 分组，同名连接、同一主机的多个标签相互独立。
        foreach (var bucket in Transfers.GroupBy(item => item.Origin?.Id)
                     .OrderByDescending(g => ActiveTerminalId.HasValue && g.Key == ActiveTerminalId))
        {
            TransferGroupViewModel? header = null;
            if (bucket.First().Origin is { } origin)
            {
                present.Add(origin.Id);
                if (ScopeIndex == 1 && ActiveTerminalId != origin.Id) continue;
                header = Header(origin);
            }
            else if (ScopeIndex == 1) continue;

            bool allPaths = search.Length == 0 || (header is not null && Matches(header.Title));
            var items = bucket.Where(item => (!OnlyFailed || item.Status == TransferStatus.Failed)
                && (allPaths || Matches(item.RemotePath) || Matches(item.LocalPath))).ToList();
            if (items.Count == 0) continue;
            if (header is not null)
            {
                header.IsCurrent = ActiveTerminalId == header.Id;
                header.IsExpanded = Filtering ? header.FilterExpanded : header.Expanded;
                header.Count = items.Count;
                rows.Add(header);
                if (!header.IsExpanded) continue;
            }
            rows.AddRange(items);
        }
        foreach (Guid id in _groups.Keys.Where(id => !present.Contains(id)).ToArray()) _groups.Remove(id);
        NoMatches = rows.Count == 0 && Filtering;

        if (rows.Count == 0)
        {
            if (VisibleRows.Count > 0) VisibleRows.Clear();
            return;
        }

        // 新任务通常只在一个组头后面插入一行，保留其余行控件和滚动位置。
        int first = 0, end = VisibleRows.Count, nextEnd = rows.Count;
        while (first < end && first < nextEnd && ReferenceEquals(VisibleRows[first], rows[first])) first++;
        while (end > first && nextEnd > first && ReferenceEquals(VisibleRows[end - 1], rows[nextEnd - 1]))
        {
            end--;
            nextEnd--;
        }
        for (int i = end - 1; i >= first; i--) VisibleRows.RemoveAt(i);
        for (int i = first; i < nextEnd; i++) VisibleRows.Insert(i, rows[i]);
    }
}
