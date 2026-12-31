using System.Collections.ObjectModel;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace VelaShell.ViewModels;

internal sealed class UploadMappingGroup(string path) : ReactiveObject
{
    public string Path { get; } = path;
    public bool Expanded { get; set => this.RaiseAndSetIfChanged(ref field, value); } = true;
    public List<UploadMappingItem> Children { get; } = [];
}

/// <summary>按远端父目录的路径段归组。像会话树一样只向视图提供展开后的行,选择始终使用映射 Id。</summary>
internal sealed class UploadMappingTree
{
    private readonly Dictionary<string, UploadMappingGroup> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, string> _bases = [];
    private readonly List<UploadMappingGroup> _ordered = [];
    public ObservableCollection<object> Rows { get; } = [];

    private sealed class Node
    {
        public Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);
        public string? Base { get; set; }
    }

    internal static string Branch(string path)
    {
        int slash = path.IndexOf('/', 1);
        return slash < 0 ? path : path[..slash];
    }

    public void Update(IReadOnlyList<UploadMappingItem> items, HashSet<string> changedBranches)
    {
        // 重名可能跨分支,折叠的分组也参与判断。只在映射增删时更新,不依赖当前可见行。
        foreach (var group in items.GroupBy(item => item.RemoteName, StringComparer.Ordinal))
        {
            bool duplicate = group.Count() > 1;
            foreach (UploadMappingItem item in group) { item.ShowRemoteParent(duplicate); }
        }

        // 一级目录映射归到 /,且只吸收自身的后代。单独的 / 映射不改变其他分支。
        var roots = new Dictionary<string, Node>(StringComparer.Ordinal);
        var affected = new List<(UploadMappingItem Item, Node Root, string[] Parts)>();
        var remaining = new HashSet<Guid>();
        foreach (UploadMappingItem item in items)
        {
            remaining.Add(item.Mapping.Id);
            string path = item.RemotePath;
            string branch = Branch(path);
            if (!changedBranches.Contains(branch)) { continue; }
            if (!roots.TryGetValue(branch, out Node? root)) { roots.Add(branch, root = new()); }
            string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            Node node = root;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (!node.Children.TryGetValue(parts[i], out Node? child))
                    node.Children.Add(parts[i], child = new());
                node = child;
            }
            node.Base = path[..(path.LastIndexOf('/') + 1)];
            affected.Add((item, root, parts));
        }
        foreach (Guid id in _bases.Keys.Where(id => !remaining.Contains(id)).ToArray()) { _bases.Remove(id); }
        foreach ((UploadMappingItem item, Node root, string[] parts) in affected)
        {
            Node node = root;
            for (int i = 0; node.Base is null; i++) { node = node.Children[parts[i]]; }
            _bases[item.Mapping.Id] = node.Base;
        }

        // 仅重排受影响分支。根组可能同时包含不同的一级目录,需要把未改动的一级映射也带上。
        var changed = new Dictionary<string, List<UploadMappingItem>>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        _ordered.Clear();
        foreach (UploadMappingItem item in items)
        {
            string path = _bases[item.Mapping.Id];
            if (seen.Add(path))
            {
                if (!_groups.TryGetValue(path, out UploadMappingGroup? group))
                    _groups.Add(path, group = new(path));
                _ordered.Add(group);
                if (path == "/" || changedBranches.Contains(Branch(path))) { changed.Add(path, []); }
            }
            if (changed.TryGetValue(path, out List<UploadMappingItem>? members)) { members.Add(item); }
        }
        foreach ((string path, List<UploadMappingItem> members) in changed)
        {
            List<UploadMappingItem> children = _groups[path].Children;
            children.Clear();
            children.AddRange(members.OrderBy(item => item.RemotePath == "/" ? 0 : item.RemotePath.Count(c => c == '/')));
        }
        foreach (string path in _groups.Keys.Where(path => !seen.Contains(path)).ToArray()) { _groups.Remove(path); }
        RefreshRows();
    }

    public void Toggle(UploadMappingGroup group)
    {
        group.Expanded = !group.Expanded;
        RefreshRows();
    }

    public void Reveal(Guid id)
    {
        if (_bases.TryGetValue(id, out string? path) && !_groups[path].Expanded) { Toggle(_groups[path]); }
    }

    private void RefreshRows()
    {
        var visible = new List<object>();
        foreach (UploadMappingGroup group in _ordered)
        {
            visible.Add(group);
            if (group.Expanded) { visible.AddRange(group.Children); }
        }
        int start = 0, end = Rows.Count, nextEnd = visible.Count;
        while (start < end && start < nextEnd && Rows[start] == visible[start]) { start++; }
        while (end > start && nextEnd > start && Rows[end - 1] == visible[nextEnd - 1]) { end--; nextEnd--; }
        for (int i = end - 1; i >= start; i--) { Rows.RemoveAt(i); }
        for (int i = start; i < nextEnd; i++) { Rows.Insert(i, visible[i]); }
    }
}
