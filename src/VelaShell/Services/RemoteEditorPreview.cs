using System.Text;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;

namespace VelaShell.Services;

internal sealed class EditorSizeLimitException() : IOException(Strings.Get("Msg_FileTooLargeForBuiltInEditor"));

/// <summary>预览保留字节范围，文本从可解码的字符或完整行开始，行号相对于预览。</summary>
internal sealed record RemoteEditorPreview(string Text, long Size, int ByteCount, bool PartialLine)
{
    internal const int DefaultBytes = 512 * 1024;

    internal static RemoteEditorPreview Decode(RemoteFileTail tail, Encoding? session)
    {
        ReadOnlySpan<byte> header = tail.Offset == 0 ? tail.Bytes : tail.Header;
        ReadOnlySpan<byte> bytes = tail.Bytes;
        Encoding? encoding = EditorEncodingDetector.DetectBom(header);
        int skip = (int)Math.Max(0, (encoding?.Preamble.Length ?? 0) - tail.Offset);
        bool partial = tail.Offset > (encoding?.Preamble.Length ?? 0);
        bool wide = encoding == Encoding.Unicode || encoding == Encoding.BigEndianUnicode;
        if (wide)
        {
            // 只对齐完整码元，文件恰好写到半个字符时等待下一轮刷新。
            skip += (int)((tail.Offset + skip) & 1);
            if (bytes.Length > 0 && (tail.Size & 1) != 0) bytes = bytes[..^1];
        }
        else if (header.Contains((byte)0) || bytes.Contains((byte)0))
        {
            throw new InvalidDataException(Strings.Get("Editor_PreviewBinary"));
        }
        bytes = bytes[Math.Min(bytes.Length, skip)..];
        // 先在原始字节上找下一行，防止截断的 UTF-8 / GBK 首字符干扰编码检测。
        if (partial)
        {
            int stride = wide ? 2 : 1;
            int low = encoding == Encoding.BigEndianUnicode ? 1 : 0;
            for (int i = 0; i + stride < bytes.Length; i += stride)
            {
                if (wide && bytes[i + 1 - low] != 0) continue;
                byte ch = bytes[i + low];
                if (ch is not (10 or 13)) continue;
                int next = i + stride;
                if (ch == 13 && bytes[next + low] == 10 && (!wide || bytes[next + 1 - low] == 0)) next += stride;
                if (next == bytes.Length) break;
                bytes = bytes[next..];
                partial = false;
                break;
            }
        }
        if (partial && wide && bytes.Length >= 2)
        {
            if (bytes[encoding == Encoding.BigEndianUnicode ? 0 : 1] is >= 0xdc and <= 0xdf) bytes = bytes[2..];
        }
        else if (partial && !wide)
        {
            int start = 0;
            while (start < Math.Min(3, bytes.Length) && (bytes[start] & 0xc0) == 0x80) start++;
            if (encoding is not null || IsUtf8(bytes[start..])) bytes = bytes[start..];
        }
        // 日志可能正写到 UTF-8 字符中间，不能因文末缺几个字节就把整段中文按会话编码解释。
        if (!wide && !bytes.IsEmpty && bytes[^1] >= 0x80)
        {
            int last = bytes.Length - 1;
            while (last > 0 && bytes.Length - last < 4 && (bytes[last] & 0xc0) == 0x80) last--;
            if (Rune.DecodeFromUtf8(bytes[last..], out _, out _) == System.Buffers.OperationStatus.NeedMoreData
                && (encoding is not null || session is null || session.CodePage == Encoding.UTF8.CodePage
                    || (!Ascii.IsValid(bytes[..last]) && IsUtf8(bytes[..last]))))
            {
                bytes = bytes[..last];
            }
        }
        encoding ??= IsUtf8(bytes) ? Encoding.UTF8 : session ?? Encoding.UTF8;
        string text = encoding.GetString(bytes);
        EditorEncodingDetector.EnsureText(text);
        return new RemoteEditorPreview(text, tail.Size, bytes.Length, partial);
    }

    private static bool IsUtf8(ReadOnlySpan<byte> bytes) => System.Text.Unicode.Utf8.IsValid(bytes);
}
