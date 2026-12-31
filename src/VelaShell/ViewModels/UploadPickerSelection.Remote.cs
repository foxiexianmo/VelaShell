using ReactiveUI;
using ReactiveUI.Primitives;
using VelaShell.Core.Ftp;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;

namespace VelaShell.ViewModels;

/// <summary>同一窗口内,指向同一远端路径的所有叶子共用一次检测及其结果。</summary>
internal sealed class UploadRemoteDirectory(string path, bool check) : ReactiveObject
{
    public string Path { get; } = path;
    public bool Checking { get; private set; } = check;
    public bool Available => Problem is null;
    public string? Problem
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(Available));
        }
    } = check ? Strings.Get("Sftp_UploadChecking") : null;

    private long _version;
    public long Start()
    {
        Checking = true;
        Problem = Strings.Get("Sftp_UploadChecking");
        return ++_version;
    }

    public bool Current(long version) => version == _version;

    public void Complete(string? problem)
    {
        ++_version;
        Checking = false;
        Problem = problem;
    }
}

internal sealed partial class UploadPickerSelection
{
    private readonly Dictionary<string, UploadRemoteDirectory> _directories = new(StringComparer.Ordinal);
    private readonly ISftpService? _service;
    private readonly Guid _session;
    private readonly CancellationTokenSource _lifetime;
    private CancellationTokenSource? _scan;

    public bool CanCheckRemote => _service is not null && CanManageMappings;
    public bool IsSubmitting { get; private set; }
    public bool TargetAvailable => !_stopping && !_lifetime.IsCancellationRequested && DirectoryFor(TargetRemotePath).Available;
    public string? TargetProblem => DirectoryFor(TargetRemotePath) is { Checking: false } target ? target.Problem : null;

    private UploadRemoteDirectory DirectoryFor(string path)
    {
        if (!_directories.TryGetValue(path, out UploadRemoteDirectory? directory))
            _directories.Add(path, directory = new(path, CanCheckRemote));
        return directory;
    }

    // 优先检测入口。其余路径按顺序发请求,避免在共享元数据通道上提前排一长串任务。
    public Task RefreshRemoteAsync()
    {
        if (!CanCheckRemote || _stopping || IsSubmitting || IsRestoring) { return Task.CompletedTask; }
        ErrorMessage = null;
        return ScanAsync();
    }

    private async Task ScanAsync(bool includeTarget = true)
    {
        _scan?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scan = scan;
        var queue = Mappings.Select(m => m.Directory).Prepend(DirectoryFor(TargetRemotePath))
            .Where(d => includeTarget || d.Path != TargetRemotePath)
            .Distinct().Select(d => (Directory: d, Version: d.Start())).ToArray();
        RaiseChanged();
        try
        {
            foreach ((UploadRemoteDirectory directory, long version) in queue)
            {
                if (scan.IsCancellationRequested) { break; }
                if (!directory.Current(version)) { continue; }
                await CheckAsync(directory, version, scan.Token);
            }
        }
        finally
        {
            if (ReferenceEquals(_scan, scan)) { _scan = null; }
        }
    }

    private async Task CheckAsync(UploadRemoteDirectory directory, long version, CancellationToken ct)
    {
        string? problem;
        try
        {
            if (directory.Path == "/")
            {
                // 部分 FTP 服务器只能从父目录取对象信息,根目录没有父项且不可能是普通文件。
                bool exists = await _service!.ExistsAsync(_session, directory.Path, ct);
                problem = exists ? null : Strings.Get("Sftp_UploadMissing");
            }
            else
            {
                RemoteFileInfo info = await _service!.GetFileInfoAsync(_session, directory.Path, ct);
                problem = info.IsDirectory ? null : Strings.Get("Sftp_UploadNotDirectory");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or VelaFtpPathNotFoundException)
        {
            problem = Strings.Get("Sftp_UploadMissing");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problem = Strings.Format("Sftp_UploadCheckFailed", ex.Message);
        }
        if (ct.IsCancellationRequested || !directory.Current(version)) { return; }
        directory.Complete(problem);
        if (directory.Path == TargetRemotePath) { RaiseChanged(); }
    }

    // 提交前再次核实目标。失败时不关窗、不更新最近上传映射。
    public async Task<UploadSelectionResult?> SubmitAsync()
    {
        if (IsSubmitting || IsRestoring || !TargetAvailable || _browser.IsDirectoryLoading || CheckedEntries.Count == 0)
            return null;
        if (!CanCheckRemote) { return Submit(); }
        IsSubmitting = true;
        UploadRemoteDirectory target = DirectoryFor(TargetRemotePath);
        long version = target.Start();
        RaiseChanged();
        try
        {
            await CheckAsync(target, version, _lifetime.Token);
            return !_stopping && target.Available && target.Path == TargetRemotePath ? Submit() : null;
        }
        finally
        {
            IsSubmitting = false;
            RaiseChanged();
        }
    }
}
