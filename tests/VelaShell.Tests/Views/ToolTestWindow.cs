using Avalonia.Controls;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

/// <summary>以原测试尺寸托管工具内容，生命周期与停靠宿主一致。</summary>
internal sealed class ToolTestWindow<T> : Window where T : DockToolView, new()
{
    public T Pane { get; } = new();

    public ToolTestWindow()
    {
        (Width, Height) = Pane switch
        {
            ProcessManagerView => (1016, 656),
            ResourceMonitorWindow => (1296, 836),
            TraceRouteWindow => (956, 536),
            ChannelManagerWindow => (740, 700),
            _ => (980, 600)
        };
        Content = Pane;
        Opened += (_, _) => Pane.OpenTool();
        Closed += (_, _) => Pane.CloseTool();
        Pane.CloseRequested += Close;
    }
}
