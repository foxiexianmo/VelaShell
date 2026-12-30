using Microsoft.Extensions.Logging;
using VelaShell.Core.Logging;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;

namespace VelaShell.Services;

/// <summary>每个内置窗口固定到打开时的会话和文件。完整加载从零开始，绝不拼接预览片段。</summary>
internal sealed class RemoteEditorSource(ISftpService service, Guid sessionId, string path,
    Func<string, Task> upload, CancellationToken lifetime, Func<long>? downloadLimit = null)
{
    private static readonly ILogger Log = AppLog.For("FileBrowser");
    private RemoteFileInfo? _baseline;

    internal Task DownloadSmallAsync(string destination, CancellationToken token) =>
        CopyAsync(destination, expectedLength: null, progress: null, token);

    internal async Task DownloadFullAsync(string destination, IProgress<int> progress, CancellationToken token)
    {
        RemoteFileInfo before = await StatAsync(token).ConfigureAwait(false);
        CheckCapacity(before.Size);
        await CopyAsync(destination, before.Size, progress, token).ConfigureAwait(false);
        RemoteFileInfo after = await StatAsync(token).ConfigureAwait(false);
        if (!SameFileState(before, after)) throw ChangedDuringRead();
        _baseline = after;
    }

    private async Task CopyAsync(string destination, long? expectedLength, IProgress<int>? progress, CancellationToken token)
    {
        // 小文件超限时转预览。完整加载必须正好读满核实过的长度并到达 EOF，防止追着日志无限读取。
        long limit = expectedLength ?? RemoteFileTail.MaxBytes;
        await using Stream file = await service.OpenReadAsync(sessionId, path, token).ConfigureAwait(false);
        long downloadBps = downloadLimit?.Invoke() ?? 0;
        Stream input = downloadBps > 0 ? new ThrottledStream(file, downloadBps) : file;
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
        byte[] buffer = new byte[64 * 1024];
        long total = 0;
        int reported = -1;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = (int)Math.Min(buffer.Length, limit - total + 1);
            int read = await input.ReadAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (read == 0)
            {
                if (expectedLength.HasValue && total != limit) throw ChangedDuringRead();
                return;
            }
            total += read;
            if (total > limit) throw expectedLength.HasValue ? ChangedDuringRead() : new EditorSizeLimitException();
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            if (progress is not null)
            {
                int percent = (int)(total * 100 / limit);
                if (percent != reported) progress.Report(reported = percent);
            }
        }
    }

    // 文档树、UTF-16 文本、撤销和保存快照会同时占用内存。按当前可用空间估算，不放宽自动预览上限。
    internal static void CheckCapacity(long bytes, long lines = 0)
    {
        GCMemoryInfo memory = GC.GetGCMemoryInfo();
        long available = memory.TotalAvailableMemoryBytes - GC.GetTotalMemory(false);
        if (memory.MemoryLoadBytes > 0)
        {
            available = Math.Min(available, memory.HighMemoryLoadThresholdBytes - memory.MemoryLoadBytes);
        }
        if (bytes < 0 || bytes > Array.MaxLength || bytes * 10 + lines * 128 > available)
        {
            throw new IOException(Strings.Get("Editor_FullMemory"));
        }
    }

    internal async Task<bool> UploadFullAsync(string localPath, Func<Task<bool>> confirmOverwrite)
    {
        RemoteFileInfo current = await StatAsync(lifetime);
        if (_baseline is null || !SameFileState(_baseline, current) || current.LastModified == default)
        {
            bool overwrite = await confirmOverwrite();
            if (!overwrite) return false;
        }
        lifetime.ThrowIfCancellationRequested();
        long savedLength = new FileInfo(localPath).Length;
        await upload(localPath);

        // 上传已成功。若复查失败或期间又有追加，不能将新的远端状态当作这次保存的基线。
        _baseline = null;
        try
        {
            RemoteFileInfo saved = await StatAsync(lifetime);
            if (saved.Size == savedLength) _baseline = saved;
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Unable to refresh file metadata after upload. The next save will require confirmation.");
        }
        return true;
    }

    private async Task<RemoteFileInfo> StatAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RemoteFileInfo info = await service.GetFileInfoAsync(sessionId, path, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (info.IsDirectory) throw new FileNotFoundException(path);
        return info;
    }

    private static bool SameFileState(RemoteFileInfo a, RemoteFileInfo b) =>
        a.Size == b.Size && a.LastModified == b.LastModified && a.LinkTarget == b.LinkTarget && a.IsSymbolicLink == b.IsSymbolicLink;

    private static IOException ChangedDuringRead() => new(Strings.Get("Editor_ChangedDuringLoad"));
}
