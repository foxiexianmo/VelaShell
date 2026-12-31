using VelaShell.Core.Resources;
using VelaShell.ViewModels;

namespace VelaShell.Services;

internal enum DropConflictChoice { Replace, KeepBoth, Cancel }

/// <summary>已定位的 Shell 目录。每个文件先下载并验证，最后在目标卷内提交。</summary>
internal static class WindowsDropDelivery
{
    private readonly record struct Existing(bool Folder, long Size, DateTime Modified);
    private readonly record struct Destination(string Path, Existing? Approved, bool Numbered);

    internal static async Task DeliverAsync(RemoteDragDownload download, string directory,
        Func<string, bool, Task<DropConflictChoice>> ask)
    {
        var ct = download.Token;
        try
        {
            download.PermitContents();
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [""] = directory };
            // 同批次稍后还要下载的原名也要留空，例如同时拖出 a 和 a (1)。
            var reserved = download.Entries.Select(e => e.RelativeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < download.Entries.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var entry = download.Entries[i];
                int separator = entry.RelativeName.LastIndexOf('\\');
                string prefix = entry.RelativeName[..(separator + 1)];
                string leaf = entry.RelativeName[(separator + 1)..];
                string parent = directories[prefix];
                CheckParent(directory, parent);
                string original = Resolve(parent, leaf);
                Destination target = await DecideAsync(original, entry.IsDirectory, ask, ct).ConfigureAwait(false);
                if (entry.IsDirectory)
                {
                    if (target.Numbered) target = Numbered();
                    CheckParent(directory, parent);
                    if (Inspect(target.Path) is { Folder: false }) target = Numbered();
                    ct.ThrowIfCancellationRequested();
                    directories.Add(entry.RelativeName + "\\", Directory.CreateDirectory(target.Path).FullName);
                    continue;
                }

                string cache = await download.FileAsync(i).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                CheckParent(directory, parent);
                string temporary = Resolve(parent, $".vela-{Guid.NewGuid():N}.tmp");
                bool created = false;
                try
                {
                    await using (var input = File.OpenRead(cache))
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        created = true;
                        await input.CopyToAsync(output, ct).ConfigureAwait(false);
                    }
                    if (download.PreserveTimestamps && entry.Modified != default) File.SetLastWriteTime(temporary, entry.Modified);
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        CheckParent(directory, parent);
                        if (target.Numbered) target = Numbered();
                        else
                        {
                            Existing? current = Inspect(original);
                            if (current != target.Approved)
                            {
                                target = await DecideAsync(original, false, ask, ct).ConfigureAwait(false);
                                continue;
                            }
                        }
                        try
                        {
                            ct.ThrowIfCancellationRequested();
                            File.Move(temporary, target.Path, overwrite: target.Approved.HasValue);
                            created = false;
                            break;
                        }
                        catch (IOException) when (!target.Approved.HasValue && Inspect(target.Path) is not null)
                        {
                            // 在最后一次检查与无覆盖移动之间出现了同名文件。保留它再作决定。
                            if (!target.Numbered) target = await DecideAsync(original, false, ask, ct).ConfigureAwait(false);
                        }
                    }
                    download.MarkDelivered(i, target.Path);
                }
                finally
                {
                    if (created)
                    {
                        CheckParent(directory, parent);
                        File.Delete(temporary);
                    }
                }

                Destination Numbered()
                {
                    IEnumerable<string> candidates = entry.IsDirectory
                        ? Enumerable.Range(1, UniqueNames.MaxAttempts).Select(n => $"{leaf} ({n})")
                        : UniqueNames.Candidates(leaf);
                    foreach (var candidate in candidates)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (reserved.Contains(prefix + candidate)) continue;
                        string path = Resolve(parent, candidate);
                        if (Inspect(path) is null) return new(path, null, true);
                    }
                    throw new IOException(Strings.Get("Sftp_NoCopyName"));
                }
            }
            download.Complete(true);
        }
        catch (Exception ex)
        {
            download.Complete(false, ex);
            throw;
        }
    }

    private static async Task<Destination> DecideAsync(string path, bool folder,
        Func<string, bool, Task<DropConflictChoice>> ask, CancellationToken ct)
    {
        if (Inspect(path) is not { } existing) return new(path, null, false);
        if (folder != existing.Folder) return new(path, null, true);
        var choice = await ask(path, folder).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return choice switch
        {
            DropConflictChoice.Replace => new(path, existing, false),
            DropConflictChoice.KeepBoth => new(path, null, true),
            _ => throw new OperationCanceledException(ct),
        };
    }

    private static string Resolve(string parent, string leaf) =>
        LocalPathSafety.TryResolveDestination(parent, leaf, out var path) ? path :
            throw new IOException(Strings.Format("Sftp_DragUnsafeDestination", Path.Combine(parent, leaf)));

    private static void CheckParent(string root, string parent)
    {
        // 对话框和传输期间，批次中已创建的父目录也可能被替换成联接点。
        for (string? current = parent; current is not null && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase);
            current = Path.GetDirectoryName(current))
        {
            if (Inspect(current) is not { Folder: true })
                throw new IOException(Strings.Format("Sftp_DragUnsafeDestination", current));
        }
    }

    private static Existing? Inspect(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(Strings.Format("Sftp_DragUnsafeDestination", path));
            if ((attributes & FileAttributes.Directory) != 0) return new(true, 0, default);
            var info = new FileInfo(path);
            return new(false, info.Length, info.LastWriteTimeUtc);
        }
        catch (FileNotFoundException) { return null; }
    }
}
