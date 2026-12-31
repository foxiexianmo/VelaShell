using System.Text;
using System.Text.RegularExpressions;
using VelaShell.Core.Data;
using VelaShell.Core.Sftp;

namespace VelaShell.Core.Ssh;

/// <summary>SSH 终端和独立 exec 通道的提权规则。登录 shell 语法探针及交互应答不改写。</summary>
public static partial class SudoCommand
{
    /// <summary>识别启动/认证命令中的登录 shell 请求，包括短选项组合。</summary>
    public static bool RequestsLogin(string? command) =>
        !string.IsNullOrWhiteSpace(command) && LoginPattern().IsMatch(command);

    [GeneratedRegex(@"(?:^|[;&|\n])\s*(?:exec\s+|command\s+)?(?:/\S*/)?sudo\s+(?:(?:-[ug]|--(?:user|group))\s+\S+\s+|-\S+\s+)*(?:--login|-[a-zA-Z]*i[a-zA-Z]*)(?:\s|$|[;&|])", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LoginPattern();

    /// <summary>在引号外分隔简单命令。保留控制当前 shell 状态的内建命令、显式提权和用户引号。</summary>
    public static string Prepare(string command, RemoteShellKind shell = RemoteShellKind.PosixSh)
    {
        if (shell is RemoteShellKind.Unknown or RemoteShellKind.NonPosix) return command;
        var result = new StringBuilder();
        int start = 0;
        char quote = '\0';

        // 已处理的前段保留在当前 shell，特别是先 cd 再运行带重定向的脚本。
        string PrepareRemaining()
        {
            string remaining = command[start..];
            string body = remaining.TrimStart();
            result.Append(remaining, 0, remaining.Length - body.Length);
            return result.Append(PrepareScript(body, shell)).ToString();
        }

        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (c == '\\' && quote != '\'') { i++; continue; }
            if (quote != '\0')
            {
                if (quote == '"' && (c == '\x60' || (c == '$' && i + 1 < command.Length && command[i + 1] == '(')))
                    return PrepareRemaining();
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') { quote = c; continue; }
            // 脚本整体交给同类 shell，避免逐行改写 here-doc、子命令或注释中的数据。
            if (c is '(' or ')' or '\x60' || (c == '#' && (i == 0 || char.IsWhiteSpace(command[i - 1])))
                || (c is '<' or '>' && !(i + 1 < command.Length && command[i + 1] == '&')))
                return PrepareRemaining();
            if (c is not (';' or '|' or '&' or '\n')) continue;
            if (c == '&' && ((i > 0 && command[i - 1] is '>' or '<') || (i + 1 < command.Length && command[i + 1] == '>'))) continue;
            if (!AppendSimple(result, command[start..i])) return PrepareRemaining();
            result.Append(c);
            start = i + 1;
        }
        if (quote != '\0') return command;
        return AppendSimple(result, command[start..]) ? result.ToString() : PrepareRemaining();
    }

    /// <summary>将完整脚本作为一个参数传递，不让外层 shell 先做命令替换或打开重定向文件。</summary>
    public static string PrepareScript(string command, RemoteShellKind shell)
    {
        string text = command.TrimStart();
        int end = text.IndexOfAny([' ', '\t', '\r', '\n']);
        string word = end < 0 ? text : text[..end];
        if (word is "" or "sudo" or "su" or "doas" or "pkexec" || word.EndsWith("/sudo", StringComparison.Ordinal))
            return command;
        if ((word is "cd" or "export" or "set" or "source" or "." or "alias" or "read" or "unset" || word.Contains('='))
            && text.IndexOfAny([';', '|', '&', '\n']) < 0 && !AssignmentWithCommand().IsMatch(text)) return command;
        string? interpreter = shell switch
        {
            RemoteShellKind.Bash => "bash",
            RemoteShellKind.Zsh => "zsh",
            RemoteShellKind.Fish => "fish",
            RemoteShellKind.PosixSh => "sh",
            _ => null
        };
        return interpreter is null ? command : $"sudo -- {interpreter} -c {RemoteSearch.QuoteFor(shell, command)}";
    }

    [GeneratedRegex(@"^[a-zA-Z_]\w*=(?:[^\s'""\\]|\\.|'[^']*'|""[^""]*"")*\s+\S+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex AssignmentWithCommand();

    private static bool StartsCompound(string word, string text)
    {
        return word is "for" or "while" or "until" or "case" or "if" or "function" or "begin" or "{" or "[["
            || (word.Contains('=') && AssignmentWithCommand().IsMatch(text));
    }

    private static bool AppendSimple(StringBuilder result, string part)
    {
        string text = part.TrimStart();
        int end = text.IndexOfAny([' ', '\t', '\r', '<', '>']);
        string word = end < 0 ? text : text[..end];
        if (StartsCompound(word, text))
            return false;
        if (word is "" or "sudo" or "su" or "doas" or "pkexec" or "cd" or "pushd" or "popd" or "dirs"
            or "alias" or "unalias" or "export" or "unset" or "set" or "source" or "." or "eval" or "exec"
            or "exit" or "return" or "logout" or "history" or "fc" or "jobs" or "fg" or "bg" or "disown"
            or "wait" or "read" or "umask" or "ulimit" or "trap" or "type" or "command" or "builtin"
            or "declare" or "local" or "readonly" or "shopt" or "bind" or "hash" or "help" or ":" or "!"
            || word.Contains('=') || word.StartsWith('!') || word.EndsWith("/sudo", StringComparison.Ordinal))
        {
            result.Append(part);
        }
        else
        {
            result.Append(part, 0, part.Length - text.Length).Append("sudo ").Append(text);
        }
        return true;
    }

    /// <summary>
    /// 后台没有交互式终端。非 root 直接让 sudo 对实际命令检查授权，失败时不降级执行。
    /// 整段脚本作为单个参数传给 sh；带远端路径参数的命令保留登录 shell 的原有转义。
    /// </summary>
    public static async ValueTask<string> BackgroundAsync(ISettingsService? settings, string command, bool script = false)
    {
        bool enabled = await IsEnabledAsync(settings).ConfigureAwait(false);
        return Background(enabled, command, script);
    }

    /// <summary>共享快照尚未发布时先加载设置，不能把未加载误判为用户关闭了 sudo。</summary>
    public static async ValueTask<bool> IsEnabledAsync(ISettingsService? settings)
    {
        if (settings is null) return false;
        var snapshot = await settings.GetSnapshotAsync().ConfigureAwait(false);
        return snapshot.TerminalBehavior.RunCommandsWithSudo;
    }

    /// <summary>已取得当前开关的会话使用同一套免交互执行规则。</summary>
    public static string Background(bool enabled, string command, bool script = false)
    {
        if (!enabled) return command;
        const string choose = "sh -c 'if [ \"$(id -u)\" = 0 ]; then exec \"$@\"; fi; exec sudo -n -- \"$@\"' vela-exec ";
        return choose + (script ? "sh -c '" + command.Replace("'", "'\\''") + "'" : command);
    }
}
