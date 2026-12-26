using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VelaShell.Core.Localization;
using VelaShell.Localization;
using VelaShell.Presentation.Commands;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
[TestCategory("UI")]
public sealed class AiAssistantTitleBarUiTests
{
    private static HeadlessUnitTestSession _session = null!;

    [ClassInitialize]
    public static void Init(TestContext _)
    {
        _session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(AiAssistantTitleBarUiTests).Assembly);
        LocalizedStrings.Instance.Attach(new LocalizationService());
    }

    [TestMethod]
    public Task ClickingTheAiMenuItem_RunsTheChatCommand_WithoutMaximizing() =>
        _session.RunOnUiAsync(() =>
        {
            var commands = new CommandRegistry();
            int opened = 0;
            commands.Register(new CommandDescriptor("velashell.ai.chat", "AI", "AI", () => opened++));
            var window = new MainWindow { DataContext = new MainWindowViewModel(commandRegistry: commands) };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var menu = window.GetVisualDescendants().OfType<Menu>().Single();
                var item = menu.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>())
                    .Single(i => Equals(i.Header, "AI"));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.AreEqual(1, opened);
                Assert.AreEqual(WindowState.Normal, window.WindowState);
            }
            finally { window.ForceClose(); }
        });
}
