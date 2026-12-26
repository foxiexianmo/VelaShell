using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using ReactiveUI.Primitives;
using VelaShell.Core.Resources;
using VelaShell.ViewModels;

namespace VelaShell.Views;

/// <summary>
/// 远端任务管理器窗口。键位与 Windows 任务管理器对齐:Del 结束任务、F5 立即刷新、
/// Esc 关闭窗口。
/// </summary>
public partial class ProcessManagerView : DockToolView
{
    /// <summary>初始化窗口并在打开时立刻取一轮数据(不必等第一个定时器周期)。</summary>
    public ProcessManagerView()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
        DataContextChanged += OnDataContextChanged;
    }

    private ProcessManagerViewModel? ViewModel => DataContext as ProcessManagerViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }
        Title = Strings.Format("Proc_TitleFormat", viewModel.HostLabel);

        // 确认与剪贴板都只有视图层拿得到,按隧道面板的做法用委托注入而不是服务定位。
        viewModel.ConfirmAction = (title, body) =>
            MessageDialog.ConfirmAsync(Host, title, body, danger: true);
        viewModel.CopyToClipboard = async text =>
        {
            if (Host.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }
        };
    }

    private void OnOpened(object? sender, EventArgs e) => _ = ViewModel?.RefreshAsync();

    private void OnClosed(object? sender, EventArgs e) => ViewModel?.Dispose();

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                RequestClose();
                e.Handled = true;
                return;
            case Key.F5:
                ViewModel?.RefreshCommand.Execute().Subscribe();
                e.Handled = true;
                return;
            // Del 只在列表有焦点时结束任务:焦点在搜索框里时它得留给文本编辑。
            case Key.Delete when ProcessList.IsKeyboardFocusWithin:
                ViewModel?.EndTaskCommand.Execute().Subscribe();
                e.Handled = true;
                return;
            default:
                base.OnKeyDown(e);
                return;
        }
    }
}
