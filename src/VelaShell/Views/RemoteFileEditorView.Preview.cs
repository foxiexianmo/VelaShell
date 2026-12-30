using Avalonia.Controls;
using Avalonia.Interactivity;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;
using VelaShell.Core.Ssh;
using VelaShell.Services;

namespace VelaShell.Views;

public partial class RemoteFileEditorView
{
    private readonly Func<int, CancellationToken, Task<RemoteFileTail>>? _readTail;
    private bool _preview;
    private bool _expanded;

    // 轮转或缩短不自动解锁编辑。只有显式下载并校验完整副本后才允许回传。
    private void EnterPreview()
    {
        _preview = true;
        _uploadAsync = null;
        _downloadAsync = null;
        Editor.IsReadOnly = true;
        Editor.SyntaxHighlighting = null;
        if (_searchPanel is not null) _searchPanel.IsReplaceMode = false;
        SaveButton.IsEnabled = false;
        SaveButton.IsVisible = false;
        PreviewBar.IsVisible = true;
        ToolTip.SetTip(AutoRefreshCheckBox, Strings.Get("Editor_PreviewTip"));
        UpdatePreviewControls();
    }

    private void UpdatePreviewControls()
    {
        bool available = !_closed && !_closingRequested && !_sourceLifetime.IsCancellationRequested;
        PreviewSizeButton.IsEnabled = available && _loaded && _refreshCancellation is null;
        PreviewRefreshButton.IsEnabled = available && _refreshCancellation is null;
        FullEditButton.IsVisible = FullSource is not null;
        FullEditButton.IsEnabled = available && (_refreshCancellation is null || _loadingFull);
        AutoRefreshCheckBox.IsEnabled = available && _loaded && !_expanded && !_loadingFull;
        RefreshIntervalInput.IsEnabled = !_expanded && !_loadingFull;
        KeepViewPositionCheckBox.IsEnabled = !_loadingFull;
    }

    private void PreviewSize_Click(object? sender, RoutedEventArgs e) => BeginPreviewRead(!_expanded);

    private void PreviewRefresh_Click(object? sender, RoutedEventArgs e)
    {
        FullEditError.IsVisible = false;
        BeginPreviewRead(_expanded);
    }

    private void BeginPreviewRead(bool expanded)
    {
        if (!_preview || _refreshCancellation is not null || _closed || _closingRequested || _sourceLifetime.IsCancellationRequested)
        {
            return;
        }
        _refreshTimer.Stop();
        _refreshCancellation = CancellationTokenSource.CreateLinkedTokenSource(_sourceLifetime);
        UpdatePreviewControls();
        _refreshTask = ReadPreviewAsync(expanded, _refreshGeneration, _refreshCancellation);
    }

    private async Task ReadPreviewAsync(bool expanded, long generation, CancellationTokenSource cancellation)
    {
        try
        {
            await LoadPreviewAsync(expanded, generation, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed && generation == _refreshGeneration && !cancellation.IsCancellationRequested)
            {
                AutoRefreshCheckBox.IsChecked = false;
                if (!_loaded)
                {
                    PreviewRange.Text = ex.Message;
                }
                else
                {
                    StatusText.Text = Strings.Format("Editor_RefreshFailed", ex.Message);
                }
            }
        }
        finally
        {
            FinishRead(cancellation);
        }
    }

    private async Task LoadPreviewAsync(bool expanded, long generation, CancellationToken token)
    {
        int limit = expanded ? RemoteFileTail.MaxBytes : RemoteEditorPreview.DefaultBytes;
        RemoteFileTail tail;
        try
        {
            token.ThrowIfCancellationRequested();
            try
            {
                tail = await _readTail!(limit, token);
            }
            catch (EndOfStreamException)
            {
                // 查询长度后恰逢截断或日志轮转，重新打开一次。
                token.ThrowIfCancellationRequested();
                tail = await _readTail!(limit, token);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or VelaSftpResumeUnsupportedException)
        {
            throw new IOException(Strings.Get("Editor_PreviewUnsupported"), ex);
        }
        token.ThrowIfCancellationRequested();
        RemoteEditorPreview data = await Task.Run(() => RemoteEditorPreview.Decode(tail, _sessionEncoding), token);
        token.ThrowIfCancellationRequested();
        if (_closed || _closingRequested || generation != _refreshGeneration) return;
        if (!_preview)
        {
            // 在取尾段期间用户仍可编辑，必须在提交时再次检查。
            if (IsDirty) throw new EditorSizeLimitException();
            EnterPreview();
        }
        _expanded = expanded;
        _loaded = true;
        ApplyRefreshedText(data.Text, generation);
        PreviewSizeButton.Content = Strings.Get(expanded ? "Editor_CollapsePreview" : "Editor_ExpandPreview");
        PreviewRange.Text = Strings.Format("Editor_PreviewRange", SizeText(data.ByteCount), SizeText(data.Size))
            + (data.PartialLine ? Strings.Get("Editor_PartialLine") : string.Empty)
            + (expanded && AutoRefreshCheckBox.IsChecked == true ? Strings.Get("Editor_PreviewPaused") : string.Empty);
        StatusText.Text = Strings.Format("Editor_RefreshedStatus", DateTime.Now.ToString("HH:mm:ss"));
    }

    private static string SizeText(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GiB",
        >= 1 << 20 => $"{bytes / (double)(1 << 20):0.##} MiB",
        >= 1024 => $"{bytes / 1024d:0.##} KiB",
        _ => $"{bytes} B"
    };
}
