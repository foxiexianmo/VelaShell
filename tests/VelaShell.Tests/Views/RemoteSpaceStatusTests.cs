using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using NSubstitute;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;
using VelaShell.Docking;
using VelaShell.Terminal.Rendering;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class RemoteSpaceStatusTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RemoteSpaceStatusTests).Assembly);

    [TestMethod]
    public Task TerminalSpaceSurvivesToolSwitchButNotCloseOrDisconnect() => Session.RunOnUiAsync(async () =>
    {
        var first = Terminal("one");
        var second = Terminal("two");
        var main = new MainWindowViewModel(sftpService: Service(first.Terminal.SessionId));
        main.Layout.AddDocument(first);
        var window = new MainWindow { DataContext = main, Width = 1300, Height = 700 };
        try
        {
            window.Show();
            var browser = main.FileBrowser;
            await browser.NavigateToAsync("/one");
            Pump(window);
            string? initial = browser.FreeSpaceText;
            Assert.IsNotNull(initial);
            var label = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RemoteFreeSpaceText");
            Assert.AreEqual(initial, label.Text);
            Assert.IsTrue(label.IsEffectivelyVisible);
            var files = window.GetVisualDescendants().OfType<FileBrowserView>().Single(v => v.DataContext == browser);
            var root = (Dock.Model.Controls.IRootDock)files.GetVisualAncestors().OfType<DockControl>().First().Layout!;
            var factory = root.Factory!;
            var group = (IDock)files.GetVisualAncestors().OfType<ToolChromeControl>().First().DataContext!;
            var tool = group.ActiveDockable!;
            factory.PinDockable(tool);
            Pump(window);
            Assert.IsTrue(factory.IsDockablePinned(tool, root));
            Assert.AreEqual(initial, label.Text);
            factory.PinDockable(tool);
            Pump(window);
            factory.FloatDockable(tool);
            Pump(window);
            var floating = (Window)TopLevel.GetTopLevel(files)!;
            Assert.AreNotSame(window, floating);
            Assert.AreEqual(initial, label.Text);
            main.FileTransfer.ShowPanel();
            Pump(floating);
            Assert.IsTrue(floating.GetVisualDescendants().OfType<FileTransferView>().Any(v => v.IsEffectivelyVisible));
            Assert.AreEqual(initial, main.StatusBar.RemoteFreeSpace);
            browser.IsVisible = false;
            Pump(window);
            Assert.IsFalse(label.IsEffectivelyVisible);
            browser.IsVisible = true;
            Assert.AreEqual(initial, main.StatusBar.RemoteFreeSpace);

            main.Layout.AddDocument(second);
            await main.FileBrowser.NavigateToAsync("/two");
            Assert.AreNotEqual(initial, main.StatusBar.RemoteFreeSpace);
            Assert.AreEqual(main.FileBrowser.FreeSpaceText, main.StatusBar.RemoteFreeSpace);
            await browser.NavigateToAsync("/background");
            Assert.AreEqual(main.FileBrowser.FreeSpaceText, main.StatusBar.RemoteFreeSpace);
            second.Terminal.ConnectionStatus = SessionStatus.Disconnected;
            Assert.IsNull(main.StatusBar.RemoteFreeSpace);
            main.Layout.ActivateDocument(first);
            Assert.AreEqual(initial, main.StatusBar.RemoteFreeSpace);
        }
        finally
        {
            window.ForceClose();
            await first.Terminal.DisposeAsync();
            await second.Terminal.DisposeAsync();
        }
    });

    [TestMethod]
    public Task FileDocumentsFollowLastInputAndOnlyTheSelectedConnection() => Session.RunOnUiAsync(async () =>
    {
        var left = Endpoint("left");
        var right = Endpoint("right");
        var files = Service(left.SessionId);
        await using var dual = new DualSftpDocumentViewModel(left, right, files, new());
        await using var single = new SftpDocumentViewModel(new SessionProfile { Name = "single" },
            Guid.NewGuid(), static (_, _) => Task.CompletedTask, files, new());
        await dual.InitialLoadTask;
        await single.InitialLoadTask;
        var main = new MainWindowViewModel(sftpService: files);
        var paired = new DualSftpDocument(dual);
        main.Layout.AddDocument(paired);
        var view = new DualSftpDocumentView { DataContext = dual };
        var window = new Window { Content = view, Width = 1400, Height = 460 };
        try
        {
            await dual.LeftFiles.NavigateToAsync("/next");
            window.Show();
            Pump(window);
            var lists = view.GetVisualDescendants().OfType<ListBox>().Where(l => l.Name == "FileList")
                .OrderBy(l => l.TranslatePoint(default, window)!.Value.X).ToArray();
            string leftSpace = Strings.Format("StatusBar_LeftFreeSpace", dual.LeftFiles.FreeSpaceText!);
            string rightSpace = Strings.Format("StatusBar_RightFreeSpace", dual.RightFiles.FreeSpaceText!);
            Assert.AreNotEqual(dual.LeftFiles.FreeSpaceText, dual.RightFiles.FreeSpaceText);
            Assert.AreEqual(leftSpace, main.StatusBar.RemoteFreeSpace);
            var rightPoint = lists[1].TranslatePoint(new Point(70, 95), window)!.Value;
            window.MouseMove(rightPoint);
            Assert.AreEqual(leftSpace, main.StatusBar.RemoteFreeSpace);
            window.MouseDown(rightPoint, MouseButton.Left);
            window.MouseUp(rightPoint, MouseButton.Left);
            Assert.AreEqual(rightSpace, main.StatusBar.RemoteFreeSpace);
            left.Session!.Status = SessionStatus.Disconnected;
            Assert.AreEqual(rightSpace, main.StatusBar.RemoteFreeSpace);
            await Task.Run(() => { right.Session!.Status = SessionStatus.Disconnected; });
            Pump(window);
            Assert.IsNull(main.StatusBar.RemoteFreeSpace);
            left.Session.Status = right.Session!.Status = SessionStatus.Connected;
            Assert.IsTrue(lists[1].ContainerFromIndex(0)!.Focus());
            var leftPoint = lists[0].TranslatePoint(new Point(70, 95), window)!.Value;
            window.MouseMove(leftPoint);
            window.MouseDown(leftPoint, MouseButton.XButton1);
            window.MouseUp(leftPoint, MouseButton.XButton1);
            Pump(window);
            Assert.AreEqual("/start", dual.LeftFiles.CurrentPath);
            Assert.AreEqual(leftSpace, main.StatusBar.RemoteFreeSpace);
            window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            Pump(window);
            Assert.AreEqual(rightSpace, main.StatusBar.RemoteFreeSpace);
            main.Layout.AddDocument(new SftpDocument(single));
            Assert.AreEqual(single.RemoteFiles.FreeSpaceText, main.StatusBar.RemoteFreeSpace);
            Assert.IsNotNull(main.StatusBar.RemoteFreeSpace);
            main.Layout.ActivateDocument(paired);
            Assert.AreEqual(rightSpace, main.StatusBar.RemoteFreeSpace);
            main.Layout.AddDocument(new ToolDocument());
            Assert.AreEqual(rightSpace, main.StatusBar.RemoteFreeSpace);
            main.Layout.RemoveDocument(paired);
            Assert.IsNull(main.StatusBar.RemoteFreeSpace);
            dual.Detach();
            Assert.IsNull(dual.RightFiles.FreeSpaceText);
            Assert.IsNull(main.StatusBar.RemoteFreeSpace);
        }
        finally { window.Close(); }
    });

    private sealed class ToolDocument : VelaShell.Docking.Model.DockDocument;

    private static TerminalDocument Terminal(string name) => new(new TerminalTabViewModel(new VelaTerminalControl())
    {
        Title = name, Profile = new() { Name = name, Host = name }, SessionId = Guid.NewGuid(),
        ConnectionStatus = SessionStatus.Connected, FileBrowserOpen = true
    });

    private static DualSftpEndpoint Endpoint(string host)
    {
        var session = new SshSession
        {
            ConnectionInfo = new() { Host = host, Username = "test", AuthMethod = AuthMethod.Password },
            Status = SessionStatus.Connected
        };
        return new(new() { Host = host, Name = host }, session.SessionId, session, static (_, _) => Task.CompletedTask);
    }

    private static ISftpService Service(Guid first)
    {
        var files = Substitute.For<ISftpService>();
        files.GetWorkingDirectoryAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns("/start");
        files.ListDirectoryAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new List<RemoteFileInfo>()));
        files.GetSpaceAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<RemoteSpaceInfo?>(new(50UL << 30,
                (call.ArgAt<Guid>(0) == first ? 12UL : 24UL) << 30, false)));
        return files;
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
