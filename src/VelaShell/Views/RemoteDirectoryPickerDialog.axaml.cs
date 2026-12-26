using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;
using VelaShell.Services;
using VelaShell.ViewModels;

namespace VelaShell.Views;

/// <summary>复制和移动共用的目录选择器。目录创建留给操作方在检查源路径和重名之后执行。</summary>
public partial class RemoteDirectoryPickerDialog : Window
{
    private readonly DirectoryNavigationPane? _pane;
    private bool _initializing = true;
    private bool _confirming;
    private bool _closing;
    private bool _closed;
    private Func<string, Task<string?>>? _resolveNewDirectory;

    /// <summary>设计期与窗口外框检查使用。</summary>
    public RemoteDirectoryPickerDialog()
    {
        InitializeComponent();
        WindowChrome.Apply(this, WindowChromeKind.Dialog, ResizeGrips);
    }

    internal RemoteDirectoryPickerDialog(DirectoryNavigationPane pane) : this()
    {
        _pane = pane;
        DataContext = pane;
        pane.PropertyChanged += OnPaneChanged;
        UpdateState();
    }

    internal static async Task<string?> PickAsync(Window owner, ISftpService service, Guid sessionId,
        string currentPath, Guid? profileId, RemoteDirectoryPickerStateStore store, CancellationToken ct, bool move = false)
    {
        ct.ThrowIfCancellationRequested();
        using var loading = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var dialog = new RemoteDirectoryPickerDialog(DirectoryNavigationPane.CreateRemote(service, sessionId, loading.Token));
        if (move) dialog.Title = Strings.MoveToPrompt;
        dialog._resolveNewDirectory = async input =>
        {
            string path = await DirectoryNavigationPane.ResolveRemotePathAsync(service, sessionId, input,
                dialog._pane!.CurrentPath, loading.Token);
            bool exists = await service.ExistsAsync(sessionId, path, loading.Token);
            return exists ? null : path;
        };
        dialog.Closed += (_, _) => loading.Cancel();
        dialog.Opened += (_, _) => FireAndForget.Run(async () =>
        {
            try
            {
                string? remembered = await store.LoadAsync(profileId, sessionId, loading.Token);
                if (!dialog._closed) { await dialog.InitializeAsync(remembered, currentPath); }
            }
            catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        });
        using CancellationTokenRegistration cancellation = ct.Register(() => Dispatcher.UIThread.Post(dialog.Cancel));
        string? selected = await dialog.ShowDialog<string?>(owner);
        ct.ThrowIfCancellationRequested();
        // 可能还要确认重命名，目录记忆由调用方在所有确认完成后更新。
        return selected;
    }

    internal async Task InitializeAsync(string? remembered, string currentPath)
    {
        if (_pane is null || _closed) { return; }
        string? firstFailure = null;
        try
        {
            foreach (string path in new[] { remembered, currentPath, "/" }
                         .OfType<string>().Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.Ordinal))
            {
                if (_closed) { return; }
                bool loaded = await _pane.NavigateAsync(path);
                if (_closed) { return; }
                if (loaded)
                {
                    if (firstFailure is not null)
                    {
                        NoticeText.Text = Strings.Format("Sftp_CopyDirectoryFallback", firstFailure, _pane.CurrentPath);
                        NoticeText.IsVisible = true;
                    }
                    return;
                }
                firstFailure ??= path;
            }
        }
        finally
        {
            _initializing = false;
            if (!_closed) { UpdateState(); }
        }
    }

    private bool CanBrowse => !_initializing && !_confirming && !_closing && !_closed;
    private void OnPaneChanged(object? sender, PropertyChangedEventArgs e) => UpdateState();
    private void UpdateState()
    {
        ContentArea.IsEnabled = CanBrowse;
        ConfirmButton.IsEnabled = CanBrowse && _pane is { HasLoaded: true, IsBusy: false };
    }

    private void OnOpenPath(object? sender, RoutedEventArgs e) => NavigateInput();
    private void NavigateInput()
    {
        if (!CanBrowse || _pane is not { } pane) return;
        FireAndForget.Run(async () =>
        {
            _confirming = true;
            UpdateState();
            try
            {
                string? missing = _resolveNewDirectory is null ? null : await _resolveNewDirectory(pane.InputPath);
                if (_closing || _closed) return;
                if (missing is null)
                    await pane.NavigateAsync(pane.InputPath);
                else
                {
                    pane.InputPath = missing;
                    pane.SelectedItem = null;
                    pane.ReportError(Strings.Format("Sftp_CreateAfterConfirm", missing));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException) { pane.ReportError(ex.Message); }
            finally
            {
                _confirming = false;
                if (!_closed) UpdateState();
            }
        });
    }
    private void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; NavigateInput(); }
    }
    private void OnParent(object? sender, RoutedEventArgs e)
    {
        if (CanBrowse && _pane is { } pane) { FireAndForget.Run(async () => { await pane.GoUpAsync(); }); }
    }
    private void OnRefresh(object? sender, RoutedEventArgs e)
    {
        if (CanBrowse && _pane is { } pane) { FireAndForget.Run(async () => { await pane.NavigateAsync(pane.CurrentPath); }); }
    }
    private void OnDirectoryDoubleTapped(object? sender, TappedEventArgs e) => EnterSelected();
    private void OnDirectoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; EnterSelected(); }
    }
    private void EnterSelected()
    {
        if (CanBrowse && _pane is { SelectedItem: { } selected } pane)
        {
            FireAndForget.Run(async () => { await pane.NavigateAsync(selected.FullPath); });
        }
    }
    private void OnConfirm(object? sender, RoutedEventArgs e) => FireAndForget.Run(ConfirmAsync);
    private async Task ConfirmAsync()
    {
        if (!CanBrowse || _pane is not { HasLoaded: true, IsBusy: false } pane) { return; }
        _confirming = true;
        UpdateState();
        try
        {
            // 未按回车的输入优先;否则采用选中子目录,没有选择时采用当前目录。
            string target = pane.InputPath != pane.CurrentPath ? pane.InputPath : pane.SelectedPath;
            string? newPath = pane.InputPath != pane.CurrentPath && _resolveNewDirectory is not null
                ? await _resolveNewDirectory(target) : null;
            if (_closed || _closing) return;
            bool valid = newPath is not null || await pane.NavigateAsync(target);
            if (!_closed && !_closing && valid)
            {
                _closing = true;
                this.PostClose(newPath ?? pane.CurrentPath);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { pane.ReportError(ex.Message); }
        finally
        {
            _confirming = false;
            if (!_closed) { UpdateState(); }
        }
    }
    private void OnCancel(object? sender, RoutedEventArgs e) => Cancel();
    private void Cancel()
    {
        if (_closed || _closing) { return; }
        _closing = true;
        // 立即取消列举,无需等待服务端返回后才能关窗。
        _pane?.Dispose();
        this.PostClose();
    }
    /// <summary>关闭即取消列举,拒绝关闭后的结果更新。</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        if (_pane is { } pane) { pane.PropertyChanged -= OnPaneChanged; pane.Dispose(); }
        base.OnClosed(e);
    }
    /// <summary>Esc 与取消按钮等价。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { e.Handled = true; Cancel(); }
    }
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { this.BeginWindowMoveDrag(e); }
    }
    private void ResizeEdge_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && WindowState == WindowState.Normal
            && sender is Border { Tag: string tag } && Enum.TryParse(tag, out WindowEdge edge))
        {
            BeginResizeDrag(edge, e);
        }
    }
}
