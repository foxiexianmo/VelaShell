using VelaShell.Core.Sftp;
using VelaShell.Services;

namespace VelaShell.ViewModels;

/// <summary>文件面板绑定的打开请求。仅完整、验证过的副本具有编辑和回传能力。</summary>
public sealed record BuiltInEditorRequest(
    RemoteFileInfoViewModel File,
    CancellationToken SourceLifetime,
    Func<int, CancellationToken, Task<RemoteFileTail>> ReadTail)
{
    internal RemoteEditorSource? FullSource { get; init; }
    /// <summary>本地完整副本路径。</summary>
    public string? LocalPath { get; init; }
    /// <summary>将已保存的副本上传至原路径。</summary>
    public Func<Task>? Upload { get; init; }
    /// <summary>将最新完整副本下载至独立暂存文件。</summary>
    public Func<string, CancellationToken, Task>? Download { get; init; }
}
