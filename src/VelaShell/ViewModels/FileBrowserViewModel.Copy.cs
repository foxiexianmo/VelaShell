using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Services;

namespace VelaShell.ViewModels;

public partial class FileBrowserViewModel
{
    internal Func<CopyConflict, Task<CopyChoice>>? ChooseCopyConflict { get; set; }
    internal bool CopyDirectoriesByEntry { get; init; }

    private Task CopyToAsync(RemoteFileInfoViewModel? file, CancellationToken ct = default) =>
        CopyEntriesAsync(this, [.. SelectionOrRow(file).Select(CopyEntry.FromRemote)], null, ct);

    internal Task CopyDroppedAsync(IReadOnlyList<RemoteFileInfoViewModel> entries, string destination) =>
        CopyEntriesAsync(this, [.. entries.Where(f => !f.IsParentEntry).Select(CopyEntry.FromRemote)], destination);

    internal async Task CopyEntriesAsync(FileBrowserViewModel? source, CopyEntry[] entries, string? destination,
        CancellationToken ct = default)
    {
        ErrorMessage = null;
        if (entries.Length == 0 || _sessionId == Guid.Empty) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, UploadLifetime, source?.UploadLifetime ?? default);
        ct = lifetime.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
            bool picker = destination is null;
            if (picker && PickRemoteDirectory is { } pick) destination = await pick(CurrentPath, ct);
            if (string.IsNullOrWhiteSpace(destination)) return;
            string path = RemoteDirectoryBookmark.NormalizeRemotePath(destination);
            var plan = new FileCopyPlan(source, this, path, ChooseCopyConflict, PromptForText);
            if (!await plan.PrepareAsync(entries, ct)) return;
            if (picker) await EnsurePickedDirectoryAsync(path, ct);
            await ExecuteCopyPlanAsync(plan, ct);
            await RefreshAsync(ct);
            if (string.IsNullOrEmpty(ErrorMessage)) SuccessMessage = Strings.Format("Sftp_CopyCompleted", entries.Length, path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ErrorMessage = ex.Message; }
    }

    private async Task EnsurePickedDirectoryAsync(string destination, CancellationToken ct)
    {
        var missing = new Stack<string>();
        for (string path = destination; path != "/"; path = RemotePath.Parent(path))
        {
            if (await UploadDirectoryService.ExistsAsync(_sessionId, path, ct)) break;
            missing.Push(path);
        }
        foreach (string path in missing)
            await UploadDirectoryService.EnsureDirectoryAsync(_sessionId, path, ct);
        if (RememberTransferDirectory is { } remember)
            await remember(destination, ct);
    }

    // 目标在本机时由来源会话下载，其他方向由目标会话执行。已确认的路径不再套用上传/下载重名策略。
    internal async Task ExecuteCopyPlanAsync(FileCopyPlan plan, CancellationToken ct)
    {
        var type = plan.Source is null ? TransferType.Upload : plan.Target is null ? TransferType.Download
            : plan.IsSameSession ? TransferType.Copy : TransferType.Relay;
        RelaySource? relay = type == TransferType.Relay && plan.Source is { } peer
            ? new(peer.UploadDirectoryService, peer.SessionId, peer.ServerDisplayName, peer.UseStagedRelaySource, peer.UseStreamedRelay)
            : null;
        var files = new List<PlannedFileTransfer>(plan.Files.Count);
        foreach (var file in plan.Files)
        {
            bool download = type == TransferType.Download;
            files.Add(new(type, download ? file.Destination : file.Source, download ? file.Source : file.Destination,
                Source: relay, UploadWriteAuthorized: type == TransferType.Upload,
                AllowSudoOverwrite: type == TransferType.Upload && file.Overwrite,
                ValidateCopy: token => plan.CheckAsync(file.Destination, file.Expected, token)));
        }

        if (type == TransferType.Upload)
        {
            var prompts = CaptureTransferPrompts?.Invoke();
            if (!await ConfirmEnoughSpaceAsync(files, plan.DirectoryPath, ConfirmLowSpace ?? prompts?.LowSpace, ct))
                throw new OperationCanceledException();
        }
        ct.ThrowIfCancellationRequested();
        await plan.CreateDirectoriesAsync(ct);
        if (files.Count == 0) return;
        TransferSink?.ShowPanel();
        int completed = 0;
        bool finished = await ExecuteResolvedBatchAsync(files, new BatchConflictDecision { OverwriteAll = true },
            (_, status) =>
            {
                if (status == TransferStatus.Completed) Interlocked.Increment(ref completed);
                return Task.CompletedTask;
            }, ct, persist: type is TransferType.Upload or TransferType.Download);
        ct.ThrowIfCancellationRequested();
        if (!finished || completed != files.Count)
            throw new IOException(ErrorMessage ?? Strings.Get("Sftp_CopyIncomplete"));
    }
}
