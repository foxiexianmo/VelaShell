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
    [DataRow("export A=2; ls | grep 'a|b'", "export A=2; sudo ls | sudo grep 'a|b'")]
    [DataRow("id 2>&1", "sudo id 2>&1")]
    [DataRow("echo 'a; b' && sudo apt-get update", "sudo echo 'a; b' && sudo apt-get update")]
    [DataRow("cat <<EOF\nplain\nEOF", "cat <<EOF\nplain\nEOF")]
    [DataRow("echo $(date)", "echo $(date)")]
    public void Prepare_HandlesSimpleListsAndProtectsShellState(string input, string expected)
    {
        Assert.AreEqual(expected, SudoCommand.Prepare(input));
    }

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
    public void Background_UsesSavedPreference_AndDoesNotRetryProgramOnFailure()
    {
        var settings = Substitute.For<ISettingsService>();
        var options = new AppSettings();
        settings.CurrentSnapshot.Returns(options);
        const string command = "sh -c 'exit 7' once";
        string result = SudoCommand.Background(settings, command);
        Assert.Contains("sudo -n", result);
        Assert.EndsWith(command, result);
        Assert.AreEqual(result.IndexOf(command, StringComparison.Ordinal), result.LastIndexOf(command, StringComparison.Ordinal));
        options.TerminalBehavior.RunCommandsWithSudo = false;
        Assert.AreEqual(command, SudoCommand.Background(settings, command));
    }
}
