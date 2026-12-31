using Avalonia.Controls;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Orientation = Dock.Model.Core.Orientation;

namespace VelaShell.Docking;

// 只保存原标签顺序和相邻分支，不回放整棵旧布局。相邻分支从内到外排列。
internal sealed record ToolHome(Alignment Edge, List<string> Tabs, int Index, List<ToolNeighbor> Neighbors);
internal sealed record ToolNeighbor(List<string> Anchors, Alignment Side, double Fraction);

internal sealed partial class ToolWorkspace
{
    private Dictionary<string, ToolHome> _homes = [];

    private sealed class ToolWindow(ToolWorkspace workspace) : HostWindow
    {
        protected override Type StyleKeyOverride => typeof(HostWindow);

        public void RestoreTools()
        {
            if (Window?.Layout is not { } root) return;
            var panes = Walk(root).OfType<Pane>().ToArray();
            // 先结束当前按钮的输入路由，最后一个工具移走时 Dock 会销毁浮窗。
            Dispatcher.UIThread.Post(() =>
            {
                if (Window?.Layout == root && !workspace._disposed)
                    workspace.RestoreTools(panes.Where(p => workspace._factory.FindRoot(p, _ => true) == root).ToArray());
            });
        }
    }

    // 菜单、双击、拖出、整组移动都经由工厂移除。DockableRemoved 发生时原标签顺序已经丢失。
    private sealed class ToolFactory(ToolWorkspace workspace) : Factory
    {
        private bool _movingGroup;

        public override void CollapseDock(IDock dock)
        {
            // Dock 会把空出来的宽度按比例分给所有兄弟节点。反复收起右侧工具时，
            // 这会逐次放大左侧资源管理器。将空间还给文档区，保留其余组的比例。
            if (dock is not IToolDock { VisibleDockables.Count: 0, Owner: IProportionalDock { VisibleDockables: { } children } }
                || !children.Contains(dock))
            {
                base.CollapseDock(dock);
                return;
            }
            var siblings = children.OfType<IDock>().Where(s => s != dock).ToArray();
            var center = siblings.FirstOrDefault(s => Walk(s).Contains(workspace._center));
            var sizes = siblings.Where(s => s != center).Select(s => (Dock: s, s.Proportion)).ToArray();
            base.CollapseDock(dock);
            if (center is null || sizes.Length == 0 || children.Contains(dock) || !children.Contains(center)
                || sizes.Any(s => !children.Contains(s.Dock) || s.Proportion is not (> 0 and < 1))) return;
            double remaining = 1 - sizes.Sum(s => s.Proportion);
            if (remaining <= 0) return;
            foreach (var (sibling, size) in sizes)
                sibling.Proportion = sibling.CollapsedProportion = size;
            center.Proportion = center.CollapsedProportion = remaining;
        }

        public override void RemoveDockable(IDockable item, bool collapse)
        {
            if (!_movingGroup) workspace.RememberHomes(item);
            base.RemoveDockable(item, collapse);
        }

        public override void SplitToWindow(IDock dock, IDockable item, double x, double y,
            double width, double height, DockWindowOptions? options)
        {
            if (workspace._drag is { Detaching: false } drag && item == drag.Group)
            {
                // 已经在移动原浮窗，空白处松手不应再拆出一个新窗口。
                if (drag.Tab is not { } tab || tab.Owner != drag.Group || drag.Group.VisibleDockables?.Contains(tab) != true)
                    return;
                dock = drag.Group;
                item = tab;
            }
            base.SplitToWindow(dock, item, x, y, width, height, options);
        }

        public override void FloatAllDockables(IDockable item, DockWindowOptions? options)
        {
            if (workspace._drag is { Tab: { } tab } drag && (item == drag.Group || item.Owner == drag.Group))
            {
                if (tab.Owner == drag.Group) FloatDockable(tab, options);
                return;
            }
            if (item.Owner is IToolDock group) workspace.RememberHomes(group);
            _movingGroup = true;
            try { base.FloatAllDockables(item, options); }
            finally { _movingGroup = false; }
        }
    }

    private IToolDock? DockedGroup(string id) =>
        Item(id) is Pane { Owner: IToolDock group } pane &&
        group.VisibleDockables?.Contains(pane) == true && Walk(_root).Contains(group) ? group : null;

    private void RememberHomes(IDockable item)
    {
        if (_changing || _disposed || _root is null) return;
        foreach (var pane in Walk(item).OfType<Pane>())
        {
            if (DockedGroup(pane.Id) is not { VisibleDockables: { } tabs } group) continue;
            var neighbors = new List<ToolNeighbor>();
            IDock branch = group;
            while (branch.Owner is IProportionalDock { VisibleDockables: { } children } parent)
            {
                int index = children.IndexOf(branch);
                foreach (var other in children.OfType<IDock>().Where(d => d != branch)
                             .OrderBy(d => Math.Abs(children.IndexOf(d) - index)))
                {
                    bool before = index < children.IndexOf(other);
                    var side = parent.Orientation == Orientation.Horizontal
                        ? before ? Alignment.Left : Alignment.Right
                        : before ? Alignment.Top : Alignment.Bottom;
                    var anchors = Walk(other).Where(n => n is WorkspaceDocument or Pane).Select(n => n.Id).ToList();
                    double ratio = branch.Proportion / (branch.Proportion + other.Proportion);
                    neighbors.Add(new(anchors, side, ratio is > 0 and < 1 ? ratio : .5));
                }
                branch = parent;
            }
            _homes[pane.Id] = new(group.Alignment, tabs.Select(t => t.Id).ToList(), tabs.IndexOf(pane), neighbors);
        }
    }

    private Dictionary<string, ToolHome> PersistentHomes()
    {
        // 会话型工具只持久化类型。相邻工具的标识同样不能泄漏主机名或会话 ID。
        bool Stable(string id) => id == "terminal" || _entries.GetValueOrDefault(id)?.Persistent == true;
        var result = new Dictionary<string, ToolHome>();
        foreach (var (id, home) in _homes)
        {
            var key = PositionKey(id);
            if (home is not { Tabs: not null, Neighbors: not null }) continue;
            result[key] = new(home.Edge, home.Tabs.Where(Stable).ToList(),
                home.Tabs.Take(home.Index).Count(Stable),
                home.Neighbors.Where(n => n?.Anchors is not null)
                    .Select(n => n with { Anchors = n.Anchors.Where(Stable).ToList() }).ToList());
        }
        return result;
    }

    private ToolHome? Home(Pane pane) =>
        _homes.GetValueOrDefault(pane.Id) ?? _homes.GetValueOrDefault(PositionKey(pane.Id));

    private void RestoreTools(Pane[] panes)
    {
        if (_changing || _disposed || panes.Length == 0) return;
        var active = panes.Where(p => p.Owner is IToolDock dock && dock.ActiveDockable == p).ToArray();
        _changing = true;
        try
        {
            // 先还原锚点较少的窗格，再插回与它同组的标签。
            foreach (var pane in panes.OrderBy(p => Home(p)?.Tabs?.Count ?? 0))
            {
                if (Item(pane.Id) != pane || _factory.FindRoot(pane, _ => true) == _root) continue;
                _factory.RemoveDockable(pane, true);
                if (!ReturnToGroup(pane)) Place(pane);
            }
            foreach (var pane in active)
                if (DockedGroup(pane.Id) is not null) _factory.SetActiveDockable(pane);
        }
        finally
        {
            _changing = false;
            Changed();
        }
    }

    private bool ReturnToGroup(Pane pane)
    {
        if (Home(pane) is not { Tabs: { } tabs, Neighbors: { } neighbors } home) return false;
        foreach (string id in tabs)
        {
            if (id == pane.Id || DockedGroup(id) is not { VisibleDockables: { } current } group) continue;
            int index = tabs.Take(home.Index).Count(t => current.Any(n => n.Id == t));
            _factory.InsertDockable(group, pane, index);
            return true;
        }
        foreach (var neighbor in neighbors)
        {
            if (neighbor is not { Anchors: { } ids, Fraction: > 0 and < 1 }) continue;
            // 原相邻区域也可能是含终端和文件浏览器的整列。
            var anchors = ids.Select(id => id == "terminal" ? (IDock)_center : DockedGroup(id))
                .OfType<IDock>().Distinct().ToArray();
            if (anchors.Length == 0) continue;
            var anchor = anchors[0];
            while (anchor.Owner is IProportionalDock parent && !anchors.All(a => Walk(anchor).Contains(a)))
                anchor = parent;
            SplitBeside(pane, anchor, neighbor.Side, home.Edge, neighbor.Fraction);
            return true;
        }
        return false;
    }
}
