using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Ssh;

namespace VelaShell.Core.Sftp;

public partial class SftpService
{
    // 仅文件管理器在收到对应 SFTP 请求的权限拒绝后调用。插件、编辑器、远端复制和中转不走这里。
    // 路径只作位置参数；固定工作目录后使用相对文件名，禁止经过链接切换物理父目录。
    private const string UploadParent = """
        unset CDPATH
        dir=${1%/*}; name=${1##*/}; dir=${dir:-/}
        cd -P "$dir" && [ "$PWD" = "$dir" ] || exit 125
        file="./$name"
        """;

    private const string UploadDirectory = """
        [ ! -L "$file" ] || exit 125
        if [ ! -d "$file" ]; then mkdir "$file" || [ -d "$file" ] || exit 124; fi
        [ ! -L "$file" ] && [ -d "$file" ] || exit 125
        echo vela-directory
        """;

    private const string UploadCheck = """
        if [ -e "$file" ] || [ -L "$file" ]; then echo vela-present; else echo vela-absent; fi
        """;

    // 在目标所在文件系统的私有子目录接收完整内容。即使断线也不截断原文件。
    // 新文件用无覆盖的硬链接提交；仅显式允许覆盖时才替换普通文件，并保留原属主和普通权限位。
    private const string UploadBody = """
        metadata() {
          [ ! -L "$1" ] && [ -f "$1" ] || return 1
          stat -c '%u:%g %a %d:%i:%s:%y:%z' "$1"
        }
        before=
        if [ -e "$file" ] || [ -L "$file" ]; then
          [ "$3" = 1 ] || exit 123
          before=$(metadata "$file") || exit 125
        fi
        stage=$(mktemp -d .vela-upload.XXXXXXXXXX) || exit 124
        cd -P "$stage" && [ "$PWD" = "${dir%/}/$stage" ] || exit 125
        uid=$(id -u) || exit 125
        case "$(stat -c '%u:%a' .)" in "$uid:700"|"$uid:2700") ;; *) exit 125;; esac
        trap 'rm -f ./data; rmdir "../$stage"' EXIT
        trap 'exit 122' HUP INT TERM
        target="../$name"
        echo vela-upload-ready
        (set -C; cat > ./data) || exit 124
        [ "$(wc -c < ./data)" -eq "$2" ] || exit 122
        if [ "$4" != - ]; then touch -m -d "@$4" ./data 2>/dev/null || :; fi
        if [ -n "$before" ]; then
          now=$(metadata "$target") && [ "$now" = "$before" ] || exit 123
          owner=${before%% *}; mode=${before#* }; mode=${mode%% *}
          case "$mode" in ????*) exit 125;; esac
          chown "$owner" ./data && chmod "$mode" ./data || exit 124
        fi
        if [ "$5" = 1 ]; then sync ./data || exit 124; fi
        if [ -n "$before" ]; then
          now=$(metadata "$target") && [ "$now" = "$before" ] || exit 123
          mv -fT ./data "$target" || exit 124
        else
          ln -T ./data "$target" || {
            if [ -e "$target" ] || [ -L "$target" ]; then exit 123; fi
            exit 124
          }
        fi
        echo vela-upload-done
        """;

    /// <inheritdoc />
    public async Task<bool> TryCreateDeniedUploadDirectoryAsync(Guid sessionId, string remotePath, CancellationToken cancellationToken)
    {
        string? reply = await RunUploadMetadataAsync(sessionId, remotePath, UploadDirectory, cancellationToken).ConfigureAwait(false);
        return reply == "vela-directory";
    }

    /// <inheritdoc />
    public async Task<bool?> TryCheckDeniedUploadTargetAsync(Guid sessionId, string remotePath, CancellationToken cancellationToken)
    {
        string? reply = await RunUploadMetadataAsync(sessionId, remotePath, UploadCheck, cancellationToken).ConfigureAwait(false);
        return reply switch { "vela-present" => true, "vela-absent" => false, _ => null };
    }

    private async Task<string?> RunUploadMetadataAsync(Guid id, string path, string action, CancellationToken ct)
    {
        var request = await PrepareUploadCommandAsync(id, path, action, ct).ConfigureAwait(false);
        if (request is not { } upload) return null;
        var result = await upload.Client.RunCommandDetailedAsync(upload.Command, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        CheckUploadExit(path, result.ExitCode);
        return result.StandardOutput.Trim();
    }

    /// <inheritdoc />
    public async Task<bool> TryUploadDeniedFileAsync(Guid sessionId, string localPath, string remotePath, bool overwrite,
        IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var (limit, _, preserveTime, fsync) = await GetTransferTuningAsync().ConfigureAwait(false);
        var request = await PrepareUploadCommandAsync(sessionId, remotePath, UploadBody, cancellationToken).ConfigureAwait(false);
        if (request is not { } upload) return false;

        // 无法原地续写受保护文件时从头暂存，不将已有内容当作本次上传的一部分。
        var file = new FileInfo(localPath);
        long length = file.Length;
        string time = preserveTime
            ? new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "-";
        string args = FormattableString.Invariant($" {length} {(overwrite ? 1 : 0)} {time} {(fsync ? 1 : 0)}");
        var source = OpenLocalRead(localPath);
        await using Stream input = limit > 0 ? new ThrottledStream(source, limit) : source;
        var reporter = new TransferProgressThrottle(progress, file.Name, length);
        int exit = await upload.Client.UploadCommandBytesAsync(upload.Command + args, input, bytes =>
        {
            if ((long)bytes < length) reporter.Report((long)bytes);
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        CheckUploadExit(remotePath, exit);
        reporter.ReportFinal(length);
        return true;
    }

    private async Task<(ISshClientWrapper Client, string Command)?> PrepareUploadCommandAsync(
        Guid id, string path, string action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await SudoCommand.IsEnabledAsync(_settingsService).ConfigureAwait(false) ||
            !path.StartsWith('/') || path.Contains('\0') || path.Split('/').Skip(1).Any(part => part is "" or "." or "..") ||
            !CanPassPathToCommand(id, path) || _connectionService.GetClient(id) is not { IsConnected: true } client)
            return null;
        var info = _connectionService.GetSession(id)?.ConnectionInfo;
        var shell = await RemoteShellProbe.DetectAsync(client,
            RemoteShellProbe.CacheKey(info?.Host, info?.Port ?? 22, info?.Username), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (shell is not (RemoteShellKind.Bash or RemoteShellKind.Zsh or RemoteShellKind.PosixSh or RemoteShellKind.Fish)
            || !await SudoCommand.IsEnabledAsync(_settingsService).ConfigureAwait(false)
            || !ReferenceEquals(client, _connectionService.GetClient(id))) return null;
        string script = (UploadParent + "\n" + action).ReplaceLineEndings("\n");
        string command = $"sh -c {RemoteSearch.QuoteFor(shell, script)} vela-upload {RemoteSearch.QuoteFor(shell, path)}";
        return (client, SudoCommand.Background(true, command));
    }

    private static void CheckUploadExit(string path, int exit)
    {
        if (exit == 0) return;
        throw new VelaSftpPermissionDeniedException(exit == 123
            ? Strings.Format("Sftp_SudoUploadConflict", path)
            : Strings.Format("Sftp_SudoUploadFailed", path, exit));
    }
}
