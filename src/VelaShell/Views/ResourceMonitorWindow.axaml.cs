using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VelaShell.Core.Resources;
using VelaShell.ViewModels;

namespace VelaShell.Views;

/// <summary>资源监视工具。打开时采样，关闭时停表。</summary>
public partial class ResourceMonitorWindow : DockToolView
{
    /// <summary>初始化窗口并接线关闭时的清理。</summary>
    public ResourceMonitorWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += (_, _) => ViewModel?.Dispose();
        DataContextChanged += (_, _) =>
        {
            if (ViewModel is { } vm)
            {
                Title = Strings.Format("Monitor_TitleFormat", vm.HostName);
            }
        };
    }

    private ResourceMonitorWindowViewModel? ViewModel => DataContext as ResourceMonitorWindowViewModel;

    /// <summary>打开即拉一次数据 —— 不让用户对着空图表等一个采样周期。</summary>
    private void OnOpened(object? sender, EventArgs e) => _ = ViewModel?.RefreshAsync();

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RequestClose();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }
}
