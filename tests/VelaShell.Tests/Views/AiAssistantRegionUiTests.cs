using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelaShell.Core.Localization;
using VelaShell.Docking.Model;
using VelaShell.Localization;
using VelaShell.PluginSdk.Logging;
using VelaShell.PluginSdk.Ui;
using VelaShell.Services.Plugins;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
[TestCategory("UI")]
public sealed class AiAssistantRegionUiTests
{
    private static HeadlessUnitTestSession _session = null!;

    [ClassInitialize]
    public static void Init(TestContext _)
    {
        _session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(AiAssistantRegionUiTests).Assembly);
        LocalizedStrings.Instance.Attach(new LocalizationService());
    }

    private sealed class NullLog : IPluginLogger
    {
        public void Write(PluginLogLevel level, string message, Exception? exception = null) { }
    }

    private sealed class TestDocument : DockDocument;

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }


    [TestMethod]
    public Task HostRouting_HideAndActivatePreserveContent_DisposeClosesOnce() =>
        _session.RunOnUiAsync(async () =>
        {
            var vm = new MainWindowViewModel();
            var terminal = new TestDocument { Id = "terminal", Title = "terminal" };
            vm.Layout.AddDocument(terminal);
            DockNode originalRoot = vm.Layout.Root;
            DockDocument? originalActive = vm.Layout.ActiveDocument;
            using var api = new PluginUiApi("velashell.ai", new NullLog(), () => vm);
            var content = new TextBox { Text = "unfinished question" };
            IPluginPanel panel = await api.ShowPanelAsync(
                new() { Title = "AI", Placement = PanelPlacement.Right, PlacementRatio = 0.85 }, () => content);
            int closed = 0;
            panel.Closed += () => closed++;

            Assert.AreSame(originalRoot, vm.Layout.Root);
            Assert.AreSame(originalActive, vm.Layout.ActiveDocument);
            Assert.AreSame(terminal, vm.Layout.AllDocuments().Single());
            Assert.AreSame(content, vm.AiAssistant.Content);
            vm.AiAssistant.Hide();
            Assert.IsTrue(panel.IsOpen);
            Assert.AreEqual(0, closed);
            await panel.ActivateAsync();
            Assert.IsTrue(vm.AiAssistant.IsVisible);
            Assert.AreSame(originalActive, vm.Layout.ActiveDocument);
            Assert.AreSame(content, vm.AiAssistant.Content);
            Assert.AreEqual("unfinished question", content.Text);

            api.Dispose();
            await panel.CloseAsync();
            Assert.AreEqual(1, closed);
            Assert.IsFalse(panel.IsOpen);
            Assert.IsNull(vm.AiAssistant.Content);
            Assert.IsFalse(vm.AiAssistant.IsVisible);
        });

    /// <summary>
    /// AI 插件另开的文档(改动对比,Placement=Tabs)进主标签区,不去抢聊天面板占着的专属区 ——
    /// 以前一律送进专属区,Attach 抛「已有内容」,插件只能退回一个独立小窗。
    /// </summary>
    [TestMethod]
    public Task HostRouting_AiSecondaryDocument_GoesToMainTabArea() =>
        _session.RunOnUiAsync(async () =>
        {
            var vm = new MainWindowViewModel();
            var terminal = new TestDocument { Id = "terminal", Title = "terminal" };
            vm.Layout.AddDocument(terminal);
            using var api = new PluginUiApi("velashell.ai", new NullLog(), () => vm);
            var chat = new TextBox { Text = "chat" };
            IPluginPanel chatPanel = await api.ShowPanelAsync(
                new() { Title = "AI", Placement = PanelPlacement.Right }, () => chat);
            Assert.AreSame(chat, vm.AiAssistant.Content);

            var diff = new TextBox { Text = "diff" };
            IPluginPanel diffPanel = await api.ShowPanelAsync(
                new() { Title = "a.cs (changes)", Placement = PanelPlacement.Tabs }, () => diff);

            Assert.AreSame(chat, vm.AiAssistant.Content, "the chat panel keeps the AI region");
            Assert.HasCount(2, vm.Layout.AllDocuments());
            Assert.AreSame(vm.Layout.FindGroup(terminal), vm.Layout.FindGroup(vm.Layout.ActiveDocument!),
                "the diff lands in the main tab group, next to the terminal");
            Assert.AreSame(diff, ((VelaShell.Docking.PluginDocument)vm.Layout.ActiveDocument!).CreateView());
            Assert.IsTrue(diffPanel.IsOpen);

            await diffPanel.CloseAsync();
            Assert.AreSame(terminal, vm.Layout.AllDocuments().Single());
            Assert.IsTrue(chatPanel.IsOpen);
            api.Dispose();
            await chatPanel.CloseAsync();
        });

    [TestMethod]
    public Task AssistantSharesTheToolLayoutAndKeepsPluginContent() =>
        _session.RunOnUiAsync(async () =>
        {
            var vm = new MainWindowViewModel();
            using var api = new PluginUiApi("velashell.ai", new NullLog(), () => vm);
            var window = new MainWindow { DataContext = vm, Width = 1000, Height = 600 };
            window.Show();
            try
            {
                var content = new TextBox { Text = "draft" };
                var panel = await api.ShowPanelAsync(new() { Title = "AI", Placement = PanelPlacement.Right }, () => content);
                Layout(window);
                Assert.IsTrue(content.GetVisualAncestors().OfType<Dock.Avalonia.Controls.ToolControl>().Any());
                vm.AiAssistant.Hide();
                Layout(window);
                Assert.IsTrue(panel.IsOpen);
                Assert.IsNull(TopLevel.GetTopLevel(content));
                await panel.ActivateAsync();
                Layout(window);
                Assert.AreSame(window, TopLevel.GetTopLevel(content));
                Assert.AreEqual("draft", content.Text);
                await panel.CloseAsync();
            }
            finally { window.ForceClose(); }
        });
}
