using System.Text;
using System.Text.RegularExpressions;
using VelaShell.Core.Data;

namespace VelaShell.Core.Ssh;

/// <summary>只处理宿主发起的 SSH 命令。协议探针、交互应答和插件自己的执行通道不经过这里。</summary>
public static partial class SudoCommand
{
    /// <summary>识别启动/认证命令中的登录 shell 请求，包括短选项组合。</summary>
    public static bool RequestsLogin(string? command) =>
        !string.IsNullOrWhiteSpace(command) && LoginPattern().IsMatch(command);

    [GeneratedRegex(@"(?:^|[;&|\n])\s*(?:exec\s+|command\s+)?(?:/\S*/)?sudo\s+(?:(?:-[ug]|--(?:user|group))\s+\S+\s+|-\S+\s+)*(?:--login|-[a-zA-Z]*i[a-zA-Z]*)(?:\s|$|[;&|])", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LoginPattern();

    /// <summary>在引号外分隔简单命令。保留控制当前 shell 状态的内建命令、显式提权和用户引号。</summary>
    public static string Prepare(string command)
    {
        var result = new StringBuilder();
        int start = 0;
        char quote = '\0';
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (c == '\\' && quote != '\'') { i++; continue; }
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') { quote = c; continue; }
            // 无法安全拆分的脚本保持原文，避免改写 here-doc、子命令或注释中的数据。
            if (c is '(' or ')' or '\x60' || (c == '#' && (i == 0 || char.IsWhiteSpace(command[i - 1])))
                || (c == '<' && i + 1 < command.Length && command[i + 1] == '<')) return command;
            if (c is not (';' or '|' or '&' or '\n')) continue;
            if (c == '&' && ((i > 0 && command[i - 1] is '>' or '<') || (i + 1 < command.Length && command[i + 1] == '>'))) continue;
            if (!AppendSimple(result, command[start..i])) return command;
            result.Append(c);
            start = i + 1;
        }
        return quote == '\0' && AppendSimple(result, command[start..]) ? result.ToString() : command;
    }

    private static bool AppendSimple(StringBuilder result, string part)
    {
        string text = part.TrimStart();
        int end = text.IndexOfAny([' ', '\t', '\r', '<', '>']);
        string word = end < 0 ? text : text[..end];
        if (word is "for" or "while" or "until" or "case" or "if" or "function" or "begin" or "{" or "[[")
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
    /// 后台没有交互式终端。先单独检查免交互授权，再且仅执行一次原命令。
    /// 整段脚本作为单个参数传给 sh；带远端路径参数的命令保留登录 shell 的原有转义。
    /// </summary>
    public static string Background(ISettingsService? settings, string command, bool script = false)
    {
        if (settings?.CurrentSnapshot?.TerminalBehavior.RunCommandsWithSudo != true) return command;
        const string choose = "sh -c 'if [ \"$(id -u)\" != 0 ] && command -v sudo >/dev/null 2>&1 && sudo -n -v 2>/dev/null; then exec sudo -n \"$@\"; fi; exec \"$@\"' vela-exec ";
        return choose + (script ? "sh -c '" + command.Replace("'", "'\\''") + "'" : command);
    }
}
