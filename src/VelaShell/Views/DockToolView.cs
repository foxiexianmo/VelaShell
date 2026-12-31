using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace VelaShell.Views;

/// <summary>窗口内容的生命周期由停靠模型驱动。切换标签、浮动和重新停靠不会释放任务。</summary>
public class DockToolView : UserControl
{
    private protected Window Host => TopLevel.GetTopLevel(this) as Window
        ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
        ?? throw new InvalidOperationException("The tool has no host window.");
    internal string? Title { get; set; }
    internal event EventHandler? Opened;
    internal event EventHandler? Closed;
    internal event Action? CloseRequested;

    internal void OpenTool() => Opened?.Invoke(this, EventArgs.Empty);

    private protected void RequestClose() => CloseRequested?.Invoke();

    internal void CloseTool() => OnClosed(EventArgs.Empty);

    private protected virtual void OnClosed(EventArgs e) => Closed?.Invoke(this, e);
}