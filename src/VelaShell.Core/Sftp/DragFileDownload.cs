using System.Buffers;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;

namespace VelaShell.Core.Sftp;

/// <summary>Windows 已拿到文件描述符。缓存只写入已声明的字节，不能等持续追加的文件到达 EOF。</summary>
internal static class DragFileDownload
{
    internal static async Task CopyAsync(Stream source, string remotePath, string cachePath, long size,
        long offset, long bytesPerSecond, IProgress<TransferProgress>? progress, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, size);
        token.ThrowIfCancellationRequested();
        if (offset > 0) { source.Seek(offset, SeekOrigin.Begin); }
        await using var cache = new FileStream(cachePath, offset > 0 ? FileMode.Open : FileMode.Create,
            FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0)
        {
            cache.SetLength(offset);
            cache.Position = offset;
        }
        Stream sink = bytesPerSecond > 0 ? new ThrottledStream(cache, bytesPerSecond) : cache;
        string name = remotePath[(remotePath.LastIndexOf('/') + 1)..];
        var reporter = new TransferProgressThrottle(progress, name, size, offset);
        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(256 * 1024, size - offset));
        try
        {
            while (offset < size)
            {
                int count = (int)Math.Min(buffer.Length, size - offset);
                int read = await source.ReadAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (read == 0) { throw new InvalidDataException(Strings.Format("Sftp_DragSourceChanged", name)); }
                await sink.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                offset += read;
                reporter.Report(offset);
            }
            await cache.FlushAsync(token).ConfigureAwait(false);
            reporter.ReportFinal(offset);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
