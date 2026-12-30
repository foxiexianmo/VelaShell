using NSubstitute;
using VelaShell.Core.Data;
using VelaShell.Core.Models;
using VelaShell.Core.Ssh;

namespace VelaShell.Core.Tests.Ssh;

[TestClass]
public sealed class SudoCommandTests
{
    [TestMethod]
    [DataRow("id", "sudo id")]
    [DataRow(" sudo ./run", " sudo ./run")]
    [DataRow("sudo -i", "sudo -i")]
    [DataRow("sudo --login", "sudo --login")]
    [DataRow("cd '/home/a & b' && ./demo", "cd '/home/a & b' && sudo ./demo")]
    [DataRow("cd /tmp\n./start", "cd /tmp\nsudo ./start")]
    [DataRow("cd /tmp && echo $(date) > log", "cd /tmp && sudo -- sh -c 'echo $(date) > log'")]
    [DataRow("sudo id; echo $(date)", "sudo id; sudo -- sh -c 'echo $(date)'")]
    [DataRow("export A=2; ls | grep 'a|b'", "export A=2; sudo ls | sudo grep 'a|b'")]
    [DataRow("id 2>&1", "sudo id 2>&1")]
    [DataRow("echo 'a; b' && sudo apt-get update", "sudo echo 'a; b' && sudo apt-get update")]
    [DataRow("cat <<EOF\nplain\nEOF", "sudo -- sh -c 'cat <<EOF\nplain\nEOF'")]
    [DataRow("echo $(date)", "sudo -- sh -c 'echo $(date)'")]
    [DataRow("echo \"$(date)\"", "sudo -- sh -c 'echo \"$(date)\"'")]
    [DataRow("A=1 env", "sudo -- sh -c 'A=1 env'")]
    [DataRow("a='1 2'", "a='1 2'")]
    [DataRow("echo hello > /var/output", "sudo -- sh -c 'echo hello > /var/output'")]
    [DataRow("cd \"$(pwd)\"", "cd \"$(pwd)\"")]
    [DataRow("sudo cat $(pwd)/f", "sudo cat $(pwd)/f")]
    public void Prepare_HandlesSimpleListsAndProtectsShellState(string input, string expected)
    {
        Assert.AreEqual(expected, SudoCommand.Prepare(input));
    }

    [TestMethod]
    [DataRow(RemoteShellKind.Bash, "sudo -- bash -c 'if true; then echo '\\''ok'\\''; fi'")]
    [DataRow(RemoteShellKind.Zsh, "sudo -- zsh -c 'if true; then echo '\\''ok'\\''; fi'")]
    [DataRow(RemoteShellKind.Fish, "sudo -- fish -c 'if true; then echo \\'ok\\'; fi'")]
    [DataRow(RemoteShellKind.NonPosix, "if true; then echo 'ok'; fi")]
    public void CompleteScriptUsesTheDetectedInterpreter(RemoteShellKind shell, string expected) =>
        Assert.AreEqual(expected, SudoCommand.Prepare("if true; then echo 'ok'; fi", shell));

    [TestMethod]
    [DataRow("sudo -i", true)]
    [DataRow("sudo -u alice --login", true)]
    [DataRow("false || sudo -Hi", true)]
    [DataRow("sudo apt-get install -i", false)]
    [DataRow("echo 'sudo -i'", false)]
    [DataRow("sudo ./demo -i", false)]
    public void DetectsLoginOptionOnlyOnSudo(string command, bool expected) =>
        Assert.AreEqual(expected, SudoCommand.RequestsLogin(command));

    [TestMethod]
    public async Task Background_UsesSavedPreference_AndDoesNotRetryProgramOnFailure()
    {
        var settings = Substitute.For<ISettingsService>();
        var options = new AppSettings();
        settings.GetSettingsAsync().Returns(options);
        const string command = "sh -c 'exit 7' once";
        string result = await SudoCommand.BackgroundAsync(settings, command);
        Assert.Contains("sudo -n", result);
        Assert.DoesNotContain("sudo -n -v", result);
        Assert.Contains("exec sudo -n -- \"$@\"", result);
        Assert.AreEqual(1, result.Split("exec \"$@\"").Length - 1, "仅已是 root 时可直接运行");
        Assert.EndsWith(command, result);
        Assert.AreEqual(result.IndexOf(command, StringComparison.Ordinal), result.LastIndexOf(command, StringComparison.Ordinal));
        options.TerminalBehavior.RunCommandsWithSudo = false;
        string plain = await SudoCommand.BackgroundAsync(settings, command);
        Assert.AreEqual(command, plain);
    }
}
