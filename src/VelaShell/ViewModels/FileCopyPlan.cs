using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Ssh;
using VelaShell.Services;

namespace VelaShell.ViewModels;

internal enum CopyTarget { Missing, File, Directory, Link }

internal sealed record CopyFile(string Source, string Destination, CopyTarget Expected)
{
    internal bool Overwrite => Expected == CopyTarget.File;
}

/// <summary>显式复制专用。只读阶段先收齐整批决定，连空目录也等所有确认完成后再建。</summary>
internal sealed class FileCopyPlan(FileBrowserViewModel? source, FileBrowserViewModel? target,
    string directory, Func<CopyConflict, Task<CopyChoice>>? choose, Func<string, string, Task<string?>>? rename)
{
    private readonly List<(string Path, CopyTarget Expected)> _directories = [];
    private readonly StringComparer _comparison = target is null && OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private HashSet<string>? _names;

    internal FileBrowserViewModel? Source => source;
    internal FileBrowserViewModel? Target => target;
    internal string DirectoryPath => directory;
    internal List<CopyFile> Files { get; } = [];
    internal bool IsSameSession => source is not null && source.SessionId == target?.SessionId;

    // 不同标签可能登录同一台主机。同一配置的同一路径同样不能覆盖自己。
    private bool SameStorage => source is null ? target is null : IsSameSession ||
        (source.QueueOrigin is { ProfileId: var id } && id != Guid.Empty && id == target?.QueueOrigin?.ProfileId);

    internal async Task<bool> PrepareAsync(CopyEntry[] entries, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (entries.Length == 0) return false;
        if (source is not null && target is { AcceptsStreamedUploads: false } && !IsSameSession)
            throw new InvalidOperationException(Strings.Format("DualSftp_CannotReceive", target.ServerDisplayName));

        var originals = new HashSet<string>(_comparison);
        if (SameStorage)
        {
            foreach (var entry in entries)
            {
                string path = Normalize(entry.Path);
                originals.Add(path);
                if (entry.Directory && IsInside(directory, path))
                    throw new IOException(Strings.Get("Sftp_CopyDirectoryInsideSource"));
            }
        }
        var reserved = new HashSet<string>(_comparison);
        var roots = new List<(CopyEntry Entry, string Path, CopyTarget Expected)>();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            string path = Combine(directory, entry.Name);
            bool same = originals.Contains(path) || reserved.Contains(path);
            CopyTarget existing = same ? CopyTarget.Link : await ProbeAsync(path, ct);
            if (existing != CopyTarget.Missing)
            {
                bool replace = !same && !entry.Link && existing == (entry.Directory ? CopyTarget.Directory : CopyTarget.File)
                    && !(entry.Directory && SameStorage && IsInside(Normalize(entry.Path), path));
                if (choose is null) throw new IOException(Strings.Get("Sftp_CopyDirectorySameSource"));
                ct.ThrowIfCancellationRequested();
                var choice = await choose(new(path, entry.Directory, replace));
                ct.ThrowIfCancellationRequested();
                if (choice == CopyChoice.Duplicate)
                {
                    string? next = await ChooseNameAsync(entry, reserved, originals, ct);
                    if (next is null) return false;
                    path = next;
                    existing = CopyTarget.Missing;
                }
                else if (choice != CopyChoice.Overwrite || !replace) return false;
            }
            reserved.Add(path);
            roots.Add((entry, path, existing));
        }

        // 已确认合并的目录只在根部询问一次。子项仍须核对类型和链接，禁止越过目标目录。
        foreach (var root in roots)
            await ExpandAsync(root.Entry, root.Path, root.Expected, 0, ct);
        ct.ThrowIfCancellationRequested();
        return true;
    }

    private string Normalize(string path) => target is null
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : RemoteDirectoryBookmark.NormalizeRemotePath(path);

    private bool IsInside(string path, string parent)
    {
        if (_comparison.Equals(path, parent)) return true;
        string prefix = parent.TrimEnd(target is null ? Path.DirectorySeparatorChar : '/') +
            (target is null ? Path.DirectorySeparatorChar : '/');
        return path.StartsWith(prefix, _comparison == StringComparer.OrdinalIgnoreCase
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private string Combine(string parent, string name)
    {
        if (target is not null && name is not ("" or "." or "..") && name.IndexOfAny(['/', '\0']) < 0)
            return RemotePath.Combine(parent, name);
        if (target is null && LocalPathSafety.TryResolveDestination(parent, name, out string path) &&
            (!OperatingSystem.IsWindows() || !name.EndsWith(' ') && !name.EndsWith('.'))) return path;
        throw new IOException(Strings.Get("Sftp_InvalidTargetName"));
    }

    private async Task<string?> ChooseNameAsync(CopyEntry entry, HashSet<string> reserved, HashSet<string> originals, CancellationToken ct)
    {
        if (rename is null) throw new IOException(Strings.Get("Sftp_ConfirmUnavailable"));
        if (_names is null)
        {
            if (target is null)
            {
                _names = await Task.Run(() => Directory.EnumerateFileSystemEntries(directory)
                    .Select(p => Path.GetFileName(p)).ToHashSet(_comparison), ct);
            }
            else
            {
                var listing = await target.UploadDirectoryService.ListDirectoryAsync(target.SessionId, directory, ct);
                _names = listing.Select(item => item.Name).ToHashSet(_comparison);
            }
        }

        var candidates = entry.Directory
            ? Enumerable.Range(1, UniqueNames.MaxAttempts).Select(i => $"{entry.Name} ({i})")
            : UniqueNames.Candidates(entry.Name);
        string title = Strings.Format("Sftp_TargetRename", entry.Name);
        foreach (string candidate in candidates)
        {
            if (_names.Contains(candidate) || reserved.Contains(Combine(directory, candidate))) continue;
            ct.ThrowIfCancellationRequested();
            string? value = await rename(title, candidate);
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(value)) return null;
            string name = value.Trim();
            if (name is "." or ".." || name.IndexOfAny(['/', '\\', '\0']) >= 0 ||
                (target is null && (!LocalPathSafety.IsSafeLeafName(name) || OperatingSystem.IsWindows() && name.EndsWith('.'))))
            {
                title = Strings.Get("Sftp_InvalidTargetName");
                continue;
            }
            string path = Combine(directory, name);
            if (!originals.Contains(path) && !reserved.Contains(path) && await ProbeAsync(path, ct) == CopyTarget.Missing)
                return path;
            _names.Add(name);
            title = Strings.Get("Sftp_CopyDirectorySameSource");
        }
        throw new IOException(Strings.Get("Sftp_NoCopyName"));
    }

    private async Task ExpandAsync(CopyEntry entry, string path, CopyTarget existing, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 64 || existing == CopyTarget.Link || (entry.Link && (source is null || existing != CopyTarget.Missing)) ||
            (existing != CopyTarget.Missing && entry.Directory != (existing == CopyTarget.Directory)))
            throw new IOException(Strings.Format("FileCopy_Unsafe", path));

        // 新目录保留 SFTP 服务端递归复制及链接语义。FTP 的 CopyAsync 仅支持文件。
        if (!entry.Directory || IsSameSession && existing == CopyTarget.Missing && !source!.CopyDirectoriesByEntry)
        {
            Files.Add(new(entry.Path, path, existing));
            return;
        }

        _directories.Add((path, existing));
        CopyEntry[] children;
        if (source is null)
        {
            children = await Task.Run(() => new DirectoryInfo(entry.Path).EnumerateFileSystemInfos().Select(f =>
            {
                ct.ThrowIfCancellationRequested();
                return new CopyEntry(f.FullName, f.Name, f is DirectoryInfo, f.Attributes.HasFlag(FileAttributes.ReparsePoint));
            }).ToArray(), ct);
        }
        else
        {
            var items = await source.UploadDirectoryService.ListDirectoryAsync(source.SessionId, entry.Path, ct);
            children = [.. items.Where(f => f.Name is not ("." or "..") && (IsSameSession || !f.IsSymbolicLink || !f.IsDirectory))
                .Select(f => new CopyEntry(f.FullPath, f.Name, f.IsDirectory, f.IsSymbolicLink))];
        }
        var destinations = new HashSet<string>(_comparison);
        foreach (var child in children)
        {
            string next = Combine(path, child.Name);
            if (!destinations.Add(next)) throw new IOException(Strings.Format("FileCopy_Unsafe", next));
            var kind = existing == CopyTarget.Missing ? CopyTarget.Missing : await ProbeAsync(next, ct);
            await ExpandAsync(child, next, kind, depth + 1, ct);
        }
    }

    private async Task<CopyTarget> ProbeAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target is null)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) return CopyTarget.Link;
                return attributes.HasFlag(FileAttributes.Directory) ? CopyTarget.Directory : CopyTarget.File;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return CopyTarget.Missing; }
        }
        var service = target.UploadDirectoryService;
        try
        {
            if (!await service.ExistsAsync(target.SessionId, path, ct)) return CopyTarget.Missing;
            var info = await service.GetFileInfoAsync(target.SessionId, path, ct);
            return info.IsSymbolicLink ? CopyTarget.Link : info.IsDirectory ? CopyTarget.Directory : CopyTarget.File;
        }
        catch (VelaSftpPermissionDeniedException denied) when (source is null && denied.AttributesPath == path)
        {
            // 提权探测只知道是否存在，不能把未知类型的目标当成普通文件覆盖。
            var exists = await service.TryCheckDeniedUploadTargetAsync(target.SessionId, path, ct);
            if (exists is null) throw;
            return exists.Value ? CopyTarget.Link : CopyTarget.Missing;
        }
    }

    internal async Task CheckAsync(string path, CopyTarget expected, CancellationToken ct)
    {
        if (target is null && !LocalPathSafety.HasNoReparsePointBelowRoot(directory, path) ||
            await ProbeAsync(path, ct) != expected)
            throw new IOException(Strings.Format("FileCopy_Changed", path));
        ct.ThrowIfCancellationRequested();
    }

    internal async Task CreateDirectoriesAsync(CancellationToken ct)
    {
        foreach (var (path, expected) in _directories)
        {
            await CheckAsync(path, expected, ct);
            if (expected == CopyTarget.Directory) continue;
            if (target is null) Directory.CreateDirectory(path);
            else
            {
                try { await target.UploadDirectoryService.EnsureDirectoryAsync(target.SessionId, path, ct); }
                catch (VelaSftpPermissionDeniedException denied) when (source is null &&
                    (denied.CreateDirectoryPath == path || denied.AttributesPath == path))
                {
                    if (!await target.UploadDirectoryService.TryCreateDeniedUploadDirectoryAsync(target.SessionId, path, ct)) throw;
                }
            }
        }
    }
}
