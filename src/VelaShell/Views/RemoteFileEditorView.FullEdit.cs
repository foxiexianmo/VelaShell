using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.ViewModels;

namespace VelaShell.Views;

public partial class RemoteFileEditorView
{
    internal RemoteEditorSource? FullSource { get; init; }
    private bool _loadingFull;
    private bool _editingFull;

    private void FullEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (_loadingFull)
        {
            FullEditButton.IsEnabled = false;
            CancelRefresh();
            return;
        }
        if (!_preview || FullSource is null || _closed || _closingRequested ||
            _sourceLifetime.IsCancellationRequested || _refreshCancellation is not null) return;

        // 与预览轮询同一时刻只允许一条读取，关窗和断开会话沿用同一取消、等待逻辑。
        CancelRefresh();
        _refreshCancellation = CancellationTokenSource.CreateLinkedTokenSource(_sourceLifetime);
        _refreshTask = LoadFullAsync(_refreshCancellation);
    }

    private async Task LoadFullAsync(CancellationTokenSource cancellation)
    {
        CancellationToken token = cancellation.Token;
        string? previousRange = PreviewRange.Text;
        _loadingFull = true;
        FullEditError.IsVisible = false;
        FullEditButton.Content = Strings.Get("Cancel");
        ToolTip.SetTip(FullEditButton, Strings.Get("Cancel"));
        UpdatePreviewControls();
        void Report(int percent)
        {
            if (_closed || token.IsCancellationRequested || cancellation != _refreshCancellation) return;
            PreviewRange.Text = Strings.Format("Editor_FullLoading", percent);
        }
        Report(0);
        try
        {
            string directory = BuiltInEditTempFiles.NewDirectory();
            if (!LocalPathSafety.TryResolveDestination(directory, Title!, out string local))
                throw new IOException(Strings.Get("KeySvc_InvalidName"));

            await BuiltInEditTempFiles.OpenOwnedAsync(directory, async () =>
            {
                await FullSource!.DownloadFullAsync(local, new Progress<int>(Report), token);
                token.ThrowIfCancellationRequested();
                var uiThread = Thread.CurrentThread;
                var prepared = await Task.Run(() =>
                {
                    var (text, encoding, size) = ReadCompleteFile(local, fullEdit: true);
                    token.ThrowIfCancellationRequested();
                    RemoteEditorSource.CheckCapacity(size, text.AsSpan().Count('\n') + (long)text.AsSpan().Count('\r'));
                    token.ThrowIfCancellationRequested();
                    var document = new TextDocument(text);
                    document.SetOwnerThread(uiThread);
                    return (document, text, encoding.Encoding, size);
                }, token);
                token.ThrowIfCancellationRequested();
                if (_closed || _closingRequested) return;

                // 预览可能在下载前已经轮转。只在片段仍是完整文件的后缀时映射光标、选区。
                string previous = Editor.Text;
                bool matches = previous.Length != 0 && prepared.text.EndsWith(previous, StringComparison.Ordinal);
                int offset = matches ? prepared.text.Length - previous.Length : 0;
                int caret = matches ? offset + Editor.CaretOffset : 0;
                int start = matches ? offset + Editor.SelectionStart : 0;
                int length = matches ? Editor.SelectionLength : 0;
                _searchPanel?.Close();
                Editor.Document = prepared.document;
                Editor.Select(start, length);
                Editor.CaretOffset = caret;

                // 从小文件刷新进入预览的窗口还持有旧副本。新副本交接成功前不删除它。
                ReleaseLocalCopy();
                _directoryLease = BuiltInEditTempFiles.TakeOwnership(local);
                _localPath = local;
                _encoding = prepared.Encoding;
                AutoRefreshCheckBox.IsChecked = false;
                _editingFull = true;
                _preview = false;
                _expanded = false;
                _loaded = true;
                _savedRevision = _revision;
                RefreshSaveIndicator();
                RefreshControls.IsVisible = PreviewBar.IsVisible = false;
                SaveButton.IsVisible = SaveButton.IsEnabled = true;
                Editor.IsReadOnly = false;
                StatusText.Text = Strings.Format("Editor_FullReady", SizeText(prepared.size), _encoding.WebName);
                UpdateCaretStatus();
                Editor.Focus();
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && !_closingRequested) Editor.TextArea.Caret.BringCaretToView();
                }, DispatcherPriority.Loaded);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_closed && !_sourceLifetime.IsCancellationRequested) StatusText.Text = Strings.Get("Msg_OperationCancelled");
        }
        catch (Exception ex)
        {
            if (!_closed && !token.IsCancellationRequested)
            {
                FullEditError.Text = ex switch
                {
                    DecoderFallbackException => Strings.Get("Editor_FullEncoding"),
                    OutOfMemoryException => Strings.Get("Editor_FullMemory"),
                    _ => ex.Message
                };
                ToolTip.SetTip(FullEditError, FullEditError.Text);
                FullEditError.IsVisible = true;
            }
        }
        finally
        {
            _loadingFull = false;
            if (_preview && !_closed)
            {
                PreviewRange.Text = previousRange;
                FullEditButton.Content = Strings.Get("Editor_FullEdit");
                ToolTip.SetTip(FullEditButton, Strings.Get("Editor_FullEditTip"));
            }
            FinishRead(cancellation);
        }
    }

    private async Task<bool> SaveFullAsync()
    {
        // 保存不可变快照，后台逐段编码，不在 UI 线程再构造一份完整字符串。
        var snapshot = Editor.Document.CreateSnapshot();
        await Task.Run(() =>
        {
            using var writer = new StreamWriter(_localPath, append: false, _encoding);
            snapshot.WriteTextTo(writer);
        });
        return await FullSource!.UploadFullAsync(_localPath, () => MessageDialog.ConfirmAsync(this,
            Strings.Get("Editor_ConfirmOverwrite"), Strings.Get("Editor_FullConflict"),
            Strings.Get("Sftp_ConflictOverwrite"), kind: MessageDialogKind.Warning, danger: true));
    }
}
