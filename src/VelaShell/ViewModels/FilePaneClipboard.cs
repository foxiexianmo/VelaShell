using VelaShell.Core.Resources;
using VelaShell.Services;

namespace VelaShell.ViewModels;

internal enum CopyChoice { Cancel, Overwrite, Duplicate }

internal sealed record CopyConflict(string Path, bool Directory, bool CanOverwrite);

internal sealed record CopyEntry(string Path, string Name, bool Directory, bool Link)
{
    internal static CopyEntry FromRemote(RemoteFileInfoViewModel item) =>
        new(item.FullPath, item.Name, item.IsDirectory, item.IsSymbolicLink);
}

/// <summary>仅保留选中时的路径和来源会话。切换目录或工具重新绑定不改变来源，也不持有已关闭的窗口。</summary>
internal sealed class FilePaneClipboard
{
    internal static FilePaneClipboard Shared { get; } = new();
    private WeakReference<FileBrowserViewModel>? _remote;
    private CopyEntry[] _entries = [];
    private readonly HashSet<object> _pasting = [];

    internal void Copy(FileBrowserViewModel source)
    {
        _entries = [.. source.SelectedFiles.Where(f => !f.IsParentEntry).Select(CopyEntry.FromRemote)];
        _remote = new(source);
    }

    internal void Copy(LocalFilePaneViewModel source)
    {
        _entries = [.. source.SelectedEntries.Where(f => !f.IsParentEntry)
            .Select(f => new CopyEntry(f.FullPath, f.Name, f.IsDirectory, f.IsReparsePoint))];
        _remote = null;
    }

    internal Task PasteAsync(FileBrowserViewModel target) => PasteAsync(target, null);
    internal Task PasteAsync(LocalFilePaneViewModel target) => PasteAsync(null, target);

    private async Task PasteAsync(FileBrowserViewModel? remote, LocalFilePaneViewModel? local)
    {
        object target = (object?)remote ?? local!;
        if (_entries.Length == 0 || !_pasting.Add(target)) return;
        try
        {
            FileBrowserViewModel? source = null;
            if (_remote is not null && (!_remote.TryGetTarget(out source) || source.UploadLifetime.IsCancellationRequested))
            {
                _entries = [];
                throw new InvalidOperationException(Strings.Get("FileCopy_Disconnected"));
            }
            if (remote is not null)
                await remote.CopyEntriesAsync(source, _entries, remote.CurrentPath);
            else
                await PasteLocalAsync(source, _entries, local!);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (remote is not null) remote.ErrorMessage = ex.Message;
            else local!.ErrorMessage = ex.Message;
        }
        finally { _pasting.Remove(target); }
    }

    private static async Task PasteLocalAsync(FileBrowserViewModel? source, CopyEntry[] entries, LocalFilePaneViewModel target)
    {
        string directory = Path.GetFullPath(target.CurrentPath);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(target.CopyLifetime, source?.UploadLifetime ?? default);
        var ct = lifetime.Token;
        target.ErrorMessage = null;
        var plan = new FileCopyPlan(source, null, directory, target.ChooseCopyConflict, target.PromptForText);
        if (!await plan.PrepareAsync(entries, ct)) return;
        if (source is null)
        {
            await plan.CreateDirectoriesAsync(ct);
            await Task.Run(() => CopyLocalFilesAsync(plan, ct), ct);
        }
        else
            await source.ExecuteCopyPlanAsync(plan, ct);
        if (target.CurrentPath == directory) await target.RefreshAsync(ct);
    }

    private static async Task CopyLocalFilesAsync(FileCopyPlan plan, CancellationToken ct)
    {
        foreach (var file in plan.Files)
        {
            ct.ThrowIfCancellationRequested();
            string path = file.Destination;
            string temp = Path.Combine(Path.GetDirectoryName(path)!, $".vela-copy-{Guid.NewGuid():N}");
            bool created = false;
            try
            {
                await using (var input = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    created = true;
                    await input.CopyToAsync(output, ct);
                }
                File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(file.Source));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(file.Source));
                await plan.CheckAsync(path, file.Expected, ct);
                File.Move(temp, path, overwrite: file.Overwrite);
                created = false;
            }
            finally
            {
                if (created) File.Delete(temp);
            }
        }
    }
}
