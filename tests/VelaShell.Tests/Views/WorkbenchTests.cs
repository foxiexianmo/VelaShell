using System.Text.Json;
using Avalonia;
using Avalonia.Interactivity;
using Dock.Model.Core;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Dock.Controls.ProportionalStackPanel;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.Terminal.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using NSubstitute;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Concurrency;
using VelaShell.Core.Data;
using VelaShell.Core.Localization;
using VelaShell.Core.Models;
using VelaShell.Core.Sftp;
using VelaShell.Core.Ssh;
using VelaShell.Docking;
using VelaShell.Docking.Controls;
using VelaShell.Localization;
using VelaShell.Infrastructure.Persistence;
using VelaShell.Presentation.Services;
using VelaShell.Presentation.ViewModels;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed partial class WorkbenchTests
{
    private static HeadlessUnitTestSession Session => HeadlessUnitTestSession.GetOrStartForAssembly(typeof(WorkbenchTests).Assembly);

    [TestMethod]
    public Task ExplorerDoubleClickFromEmptyWorkspaceStartsBothSessionsAndShowsTheirTerminals() => Session.RunOnUiAsync(async () =>
    {
        var previous = RxSchedulers.MainThreadScheduler;
        RxSchedulers.MainThreadScheduler = new AvaloniaScheduler(Dispatcher.UIThread);
        var profile = new SessionProfile
        {
            Name = "test-device", Host = "test.invalid", Username = "user", AuthMethod = AuthMethod.Password, Password = "test"
        };
        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetAllGroupsAsync().Returns(new List<ServerGroup>());
        sessions.GetAllSessionsAsync().Returns(new List<SessionProfile> { profile });
        sessions.GetSessionAsync(profile.Id).Returns(profile);
        var ssh = Substitute.For<ISshConnectionService>();
        var workflow = Substitute.For<IConnectionWorkflowService>();
        var handshakes = new List<TaskCompletionSource<SshSession>>();
        workflow.ConnectProfileAsync(Arg.Is<SessionProfile>(p => p.Id == profile.Id), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var gate = new TaskCompletionSource<SshSession>(TaskCreationOptions.RunContinuationsAsynchronously);
                handshakes.Add(gate);
                return gate.Task;
            });
        var model = new MainWindowViewModel(workflow, ssh, () => new VelaTerminalControl { CursorBlink = false },
            sessionRepository: sessions, sftpService: FileService());
        var window = new MainWindow { DataContext = model, Width = 1200, Height = 760 };
        try
        {
            window.Show();
            for (int index = 0; index < 2; index++)
            {
                await WaitForUi(window, () => SessionRow() is not null);
                Click(window, SessionRow()!, 2, 40 + 20 * index);
                await WaitForUi(window, () => model.TerminalTabs.Count() == index + 1);
                var tab = model.TerminalTabs.Last();
                Assert.AreSame(tab, model.ActiveTerminalTab);
                Assert.AreEqual(index + 1, handshakes.Count);
                AssertTerminal(window, tab, connecting: true);
                Frame(window, $"connecting-{index + 1}");

                var session = ConnectedSession(ssh, profile, $"shell-{index + 1}$ ");
                handshakes[index].SetResult(session);
                await WaitForUi(window, () => tab.IsConnected && model.FileBrowser.Files.Count > 0
                    && ((VelaTerminalControl)tab.TerminalEmulator).GetBufferLine(0).Contains($"shell-{index + 1}"));
                Assert.AreEqual(session.SessionId, model.FileBrowser.SessionId);
                AssertTerminal(window, tab, connecting: false);
                Frame(window, $"connected-{index + 1}");
            }
            var tabs = model.TerminalTabs.ToArray();
            Assert.AreNotEqual(tabs[0].SessionId, tabs[1].SessionId);
            foreach (var tab in tabs)
            {
                SelectTab(window, tab);
                Assert.AreSame(tab, model.ActiveTerminalTab);
                Assert.AreEqual(tab.SessionId, model.FileBrowser.SessionId);
                AssertTerminal(window, tab, connecting: false);
            }
            Assert.IsTrue(tabs.All(t => t.IsConnected));
        }
        finally
        {
            foreach (var gate in handshakes) gate.TrySetCanceled();
            window.ForceClose();
            RxSchedulers.MainThreadScheduler = previous;
        }

        Border? SessionRow() => window.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(b => b.Classes.Contains("session") && b.IsEffectivelyVisible
                && b.DataContext is SessionTreeNodeViewModel node && node.Id == profile.Id);
    });

    private static SshSession ConnectedSession(ISshConnectionService ssh, SessionProfile profile, string prompt)
    {
        var session = new SshSession
        {
            ConnectionInfo = new() { Host = profile.Host, Username = profile.Username, AuthMethod = profile.AuthMethod },
            Status = SessionStatus.Connected
        };
        var shell = Substitute.For<IShellStreamWrapper>();
        shell.CanRead.Returns(true);
        shell.CanWrite.Returns(true);
        shell.ReadAsync(Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(FakeShellReads.PromptThenUntilCancelled(prompt));
        var client = Substitute.For<ISshClientWrapper>();
        client.CreateShellStreamAsync(Arg.Any<string>(), 120, 32, 0, 0, 4096,
            Arg.Any<IReadOnlyDictionary<TerminalMode, uint>?>(), Arg.Any<CancellationToken>()).Returns(shell);
        ssh.GetClient(session.SessionId).Returns(client);
        return session;
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public Task CloneSessionMenu_ConnectsAnIndependentTabFromTheClickedTitle(bool light, bool split) => Session.RunOnUiAsync(async () =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var profile = new SessionProfile { Name = "build-linux", Host = "test.invalid", Username = "user", Password = "test" };
        var ssh = Substitute.For<ISshConnectionService>();
        var workflow = Substitute.For<IConnectionWorkflowService>();
        var first = ConnectedSession(ssh, profile, "original$ ");
        var second = ConnectedSession(ssh, profile, "clone$ ");
        workflow.ConnectProfileAsync(Arg.Is<SessionProfile>(p => p.Id == profile.Id), Arg.Any<CancellationToken>())
            .Returns(first, second);
        var model = new MainWindowViewModel(workflow, ssh, () => new VelaTerminalControl { CursorBlink = false },
            sftpService: FileService());
        var window = new MainWindow { DataContext = model, Width = 1200, Height = 760,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Show();
            var source = await model.TryConnectProfileAsync(profile);
            Assert.IsNotNull(source);
            await WaitForUi(window, () => ((VelaTerminalControl)source.TerminalEmulator).GetBufferLine(0).Contains("original$"));
            var shell = new VelaTerminalControl { CursorBlink = false };
            shell.Feed("PS C:\\> "u8.ToArray());
            var local = new TerminalTabViewModel(shell)
            {
                Title = "pwsh", LocalShell = new("pwsh", "PowerShell", "pwsh.exe"),
                SessionId = Guid.NewGuid(), ConnectionStatus = SessionStatus.Connected
            };
            var localDocument = new TerminalDocument(local);
            model.Layout.AddDocument(localDocument);
            if (split) model.Layout.SplitDocument(localDocument, VelaShell.Docking.Model.DockOrientation.Horizontal);
            Pump(window);
            var localMenu = OpenMenu(local);
            Assert.IsFalse(CloneItem(localMenu).IsVisible);
            localMenu.Close();
            Pump(window);
            Assert.AreSame(local, model.ActiveTerminalTab);

            var menu = OpenMenu(source);
            Assert.AreSame(local, model.ActiveTerminalTab);
            var clone = CloneItem(menu);
            Assert.AreSame(clone, menu.Items[0]);
            Assert.IsTrue(clone.IsEffectivelyVisible && clone.IsEnabled);
            Assert.IsTrue(clone.Icon is VelaShell.Controls.Controls.LucideIcon { Data: not null });
            Assert.AreEqual(Strings.Get("SshInfo_Menu"), ((MenuItem)menu.Items[1]!).Header);
            var popup = TopLevel.GetTopLevel(clone)!;
            var center = clone.TranslatePoint(new Point(clone.Bounds.Width / 2, clone.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(center);
            Pump(window);
            Assert.IsTrue(clone.IsPointerOver);
            Frame(popup, light ? "clone-light" : "clone-dark");
            popup.MouseDown(center, MouseButton.Left);
            popup.MouseUp(center, MouseButton.Left);
            await WaitForUi(window, () => model.ActiveTerminalTab is { IsConnected: true } tab
                && tab.SessionId == second.SessionId && ((VelaTerminalControl)tab.TerminalEmulator).GetBufferLine(0).Contains("clone$"));
            var copy = model.ActiveTerminalTab!;
            Assert.AreEqual(3, model.TerminalTabs.Count());
            var sourcePane = model.Layout.AllGroups().Single(g => g.Documents.OfType<TerminalDocument>().Any(d => d.Terminal == source));
            Assert.AreSame(copy, ((TerminalDocument)sourcePane.Documents.Last()).Terminal);
            Assert.IsTrue(source.IsConnected);
            Assert.AreEqual(first.SessionId, source.SessionId);
            Assert.AreNotEqual(source.SessionId, copy.SessionId);
            Assert.AreNotSame(source.TerminalEmulator, copy.TerminalEmulator);
            Assert.AreNotSame(source.InputTracker, copy.InputTracker);
            Assert.AreNotSame(source.Profile, copy.Profile);
            Assert.AreEqual(profile.Id, copy.Profile!.Id);
            Assert.IsFalse(menu.IsOpen);
            Frame(window, light ? "cloned-light" : "cloned-dark");
            SelectTab(window, source);
            Assert.AreSame(source, model.ActiveTerminalTab);
            Assert.IsTrue(((VelaTerminalControl)source.TerminalEmulator).GetBufferLine(0).Contains("original$"));
        }
        finally { window.ForceClose(); }

        ContextMenu OpenMenu(TerminalTabViewModel tab)
        {
            var item = window.GetVisualDescendants().OfType<DockTabItem>()
                .Single(t => t.DataContext is TerminalDocument doc && doc.Terminal == tab);
            var point = item.TranslatePoint(new Point(20, item.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            Pump(window);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Pump(window);
            Assert.IsTrue(item.ContextMenu!.IsOpen);
            return item.ContextMenu;
        }
        static MenuItem CloneItem(ContextMenu menu) =>
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.Get("Cmd_CloneSession")));
    });

    [TestMethod]
    public Task SwitchingFromPopulatedFileListToPendingTabClearsRowsWithoutCrashing() => Session.RunOnUiAsync(async () =>
    {
        var model = new MainWindowViewModel(sftpService: FileService());
        var profile = new SessionProfile { Name = "test-device", Host = "test.invalid" };
        var pending = new TerminalTabViewModel(new VelaTerminalControl()) { Profile = profile, ConnectionStatus = SessionStatus.Connecting };
        var connected = new TerminalTabViewModel(new VelaTerminalControl())
        {
            Profile = profile, SessionId = Guid.NewGuid(), ConnectionStatus = SessionStatus.Connected
        };
        model.Layout.AddDocument(new TerminalDocument(pending));
        model.Layout.AddDocument(new TerminalDocument(connected));
        var window = new MainWindow { DataContext = model, Width = 1200, Height = 760 };
        try
        {
            window.Show();
            await WaitForUi(window, () => window.GetVisualDescendants().OfType<ListBox>()
                .Any(list => list.Name == "FileList" && list.ContainerFromIndex(0) is not null));
            SelectTab(window, pending);
            Assert.IsTrue(model.FileBrowser.IsVisible);
            Assert.AreEqual(Guid.Empty, model.FileBrowser.SessionId);
            Assert.IsEmpty(model.FileBrowser.Files);
            Assert.IsFalse(window.GetVisualDescendants().OfType<FileBrowserView>().Single().IsEnabled);
            AssertTerminal(window, pending, connecting: true);
            SelectTab(window, connected);
            Assert.AreEqual(connected.SessionId, model.FileBrowser.SessionId);
            Assert.IsTrue(model.FileBrowser.IsVisible);
            AssertTerminal(window, connected, connecting: false);
        }
        finally { window.ForceClose(); }
    });

    private static ISftpService FileService()
    {
        var sftp = Substitute.For<ISftpService>();
        sftp.GetWorkingDirectoryAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns("/home/user");
        sftp.ListDirectoryAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<RemoteFileInfo>
            {
                new() { Name = "file.txt", FullPath = "/home/user/file.txt", Size = 12, Permissions = "-rw-r--r--",
                    IsDirectory = false, LastModified = DateTime.UtcNow, Owner = "user", Group = "user" }
            });
        return sftp;
    }

    private static async Task WaitForUi(Window window, Func<bool> ready,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ready))] string? condition = null)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            Pump(window);
            if (ready()) return;
            await Task.Delay(15);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Fail(condition);
    }

    private static void AssertTerminal(Window window, TerminalTabViewModel tab, bool connecting)
    {
        var view = window.GetVisualDescendants().OfType<TerminalTabView>().Single(v => v.IsEffectivelyVisible);
        Assert.AreSame(tab, view.DataContext);
        Assert.IsTrue(view.Bounds.Width > 0 && view.Bounds.Height > 0);
        Assert.AreEqual(connecting, tab.ShowConnectingOverlay);
        Assert.AreEqual(connecting, view.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.Text == tab.ConnectingOverlayTitle && t.IsEffectivelyVisible));
    }

    private static void SelectTab(Window window, TerminalTabViewModel tab) =>
        Click(window, window.GetVisualDescendants().OfType<DockTabItem>()
            .Single(t => t.DataContext is TerminalDocument doc && doc.Terminal == tab), 1, 20);

    private static void Click(Window window, Control control, int count, int x)
    {
        var point = control.TranslatePoint(new Point(x, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        for (int i = 0; i < count; i++)
        {
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        Pump(window);
    }

    [TestMethod]
    [DataRow(1.0, false)]
    [DataRow(1.25, true)]
    [DataRow(1.5, false)]
    [DataRow(2.0, true)]
    public Task LayoutAndResetRetainTerminal(double scale, bool light) => Session.RunOnUiAsync(() =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var sessions = Substitute.For<ISessionRepository>();
        var settings = Substitute.For<ISettingsService>();
        var profile = new SessionProfile { Name = "api-01" };
        sessions.GetSessionAsync(profile.Id).Returns(profile);
        sessions.GetAllSessionsAsync().Returns(new List<SessionProfile>
        {
            profile, new() { Name = "staging" }, new() { Name = "FTP", ConnectionType = ConnectionType.FTP }
        });
        var snapshot = new AppSettings();
        snapshot.TerminalBehavior.OutputRules =
        [
            new() { Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "ERROR", Foreground = 9, Bold = true },
            new() { Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "WARN", Foreground = 11, Background = 4, Enabled = false },
            new() { Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "Password", Action = OutputRuleActions.Respond },
            new() { Scope = OutputRuleScopes.Group, ScopeId = profile.Id, Pattern = "group" },
            new() { Scope = OutputRuleScopes.Global, Pattern = "global" }
        ];
        settings.GetSettingsAsync().Returns(snapshot);
        settings.GetStateAsync().Returns(new AppState());
        var model = new MainWindowViewModel(sessionRepository: sessions, settingsService: settings,
            quickCommands: new QuickCommandsViewModel(Substitute.For<IQuickCommandRepository>()));
        var tree = model.Sidebar.SessionTree = new SessionTreeViewModel(Substitute.For<ISessionRepository>());
        tree.Nodes.Add(new(Guid.NewGuid(), "Production", true) { IsExpanded = true });
        var terminal = new VelaTerminalControl { CursorBlink = false };
        var tab = new TerminalTabViewModel(terminal) { Title = "api-01", ConnectionStatus = SessionStatus.Connected };
        terminal.Feed("user@api-01:~$ "u8.ToArray());
        var document = new TerminalDocument(tab);
        model.Layout.AddDocument(document);
        var window = new MainWindow { DataContext = model, Width = 1200, Height = 760,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Pump(window);
            Frame(window, $"main-{scale}");
            var menu = window.GetVisualDescendants().OfType<Menu>().Single();
            Assert.AreEqual(8, menu.Items.Count);
            var items = menu.Items.OfType<MenuItem>().SelectMany(i => i.Items.OfType<MenuItem>()).ToList();
            Assert.IsTrue(items.Any(i => Equals(i.Header, "复位默认布局")));
            Assert.IsTrue(items.Any(i => Equals(i.Header, "文本着色器")));
            var center = window.GetVisualDescendants().OfType<DockWorkspaceControl>().Single();
            Assert.IsGreaterThan(400, center.Bounds.Width);
            Assert.IsTrue(window.GetVisualDescendants().OfType<SidebarView>().Any());
            var tools = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "工具"));
            var click = tools.TranslatePoint(new Point(tools.Bounds.Width / 2, tools.Bounds.Height / 2), window)!.Value;
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            Assert.IsTrue(tools.IsSubMenuOpen);
            Pump(window);
            var words = tools.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "文本着色器"));
            words.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            tools.IsSubMenuOpen = false;
            Pump(window);
            var widget = window.GetVisualDescendants().OfType<WordColorsView>().Single();
            var connections = widget.GetVisualDescendants().OfType<TreeView>().Single();
            Assert.AreEqual(1, connections.Items.Count);
            var entry = (TreeViewItem)connections.Items[0]!;
            Assert.AreEqual("api-01", ((TextBlock)entry.Header!).Text);
            Assert.AreEqual(2, entry.Items.Count);
            entry.IsExpanded = true;
            Pump(window);
            Frame(window, $"words-{scale}");
            Assert.IsTrue(window.GetVisualDescendants().OfType<WordColorsView>().Any());
            var swatches = entry.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("toolbar-btn")).ToList();
            Assert.HasCount(4, swatches);
            swatches[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(window);
            var editor = (TextColorEditor)widget.Editor!.Content!;
            var picker = editor.GetVisualDescendants().OfType<ColorView>().First();
            var choices = picker.GetVisualDescendants().OfType<ListBox>().Single();
            Assert.AreEqual(16, choices.ItemCount);
            choices.SelectedIndex = 5;
            Pump(window);
            Assert.AreEqual(9, snapshot.TerminalBehavior.OutputRules[0].Foreground);
            editor.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(window);
            var rules = snapshot.TerminalBehavior.OutputRules;
            Assert.AreEqual(5, rules[0].Foreground);
            Assert.IsTrue(rules[0].Bold);
            Assert.AreEqual(11, rules[1].Foreground);
            Assert.IsFalse(rules[1].Enabled);
            Assert.IsTrue(rules.Skip(2).All(r => r.Foreground is null));
            _ = settings.Received(1).SaveSettingsAsync(snapshot);
            string? requested = null;
            model.ToolRequested += id => requested = id;
            items.Single(i => Equals(i.Header, "保存当前布局")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(window);
            Assert.AreEqual("save", requested);
            Assert.AreSame(document, model.Layout.ActiveDocument);
            Assert.AreSame(widget, window.GetVisualDescendants().OfType<WordColorsView>().Single());
            items.Single(i => Equals(i.Header, "复位默认布局")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(window);
            Assert.AreSame(center, window.GetVisualDescendants().OfType<DockWorkspaceControl>().Single());
            Assert.AreSame(document, model.Layout.ActiveDocument);
            Assert.IsFalse(window.GetVisualDescendants().OfType<WordColorsView>().Any());
            if (scale == 1)
            {
                var terminalView = window.GetVisualDescendants().OfType<TerminalTabView>().Single();
                terminalView.OpenSearch();
                Pump(window);
                var search = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SearchBox" &&
                    b.GetVisualAncestors().OfType<ToolControl>().Any() && !b.GetVisualAncestors().OfType<QuickCommandsView>().Any());
                Assert.IsTrue(search.IsFocused, $"Focus: {window.FocusManager?.GetFocusedElement()}");
                search.Text = "user";
                Frame(window, "search");
                search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Pump(window);
                Assert.IsNull(TopLevel.GetTopLevel(search));
                Assert.IsTrue(model.FileBrowser.IsVisible);
                Pump(window);
                var files = window.GetVisualDescendants().OfType<FileBrowserView>().Single();
                Assert.IsTrue(files.GetVisualAncestors().OfType<ToolControl>().Any());
                Frame(window, "files");
                model.Commands.Execute("tools.files");
                Pump(window);
                Assert.IsNull(TopLevel.GetTopLevel(files));
                window.Width = 800;
                window.Height = 500;
                model.Commands.Execute("tools.words");
                Pump(window);
                Frame(window, "small");
                Assert.IsGreaterThan(330, center.Bounds.Width);
            }
        }
        finally { window.ForceClose(); }
    });

    [TestMethod]
    public Task UploadSwitchesToTransfersBeforeScanningAndKeepsBothPrompts() => Session.RunOnUiAsync(async () =>
    {
        var service = FileService();
        var model = new MainWindowViewModel(sftpService: service);
        var browser = new FileBrowserViewModel(service, Guid.NewGuid())
        {
            IsVisible = true, CurrentPath = "/home/user", TransferSink = model.FileTransfer,
            TransferOptions = new() { ConflictPolicy = "ask", ResumeEnabled = false, NotifyOnComplete = false }
        };
        var window = new MainWindow { DataContext = model, Width = 1100, Height = 720 };
        string folder = Directory.CreateTempSubdirectory("VelaTransfer-").FullName;
        string path = Path.Combine(folder, "file.txt");
        File.WriteAllText(path, "test");
        int writes = 0;
        bool openedBeforeSpaceCheck = false;
        FileTransferView? ActiveTransfer() => window.GetVisualDescendants().OfType<FileTransferView>()
            .SingleOrDefault(v => v.IsEffectivelyVisible);
        service.GetSpaceAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (model.FileTransfer.IsPreparing) openedBeforeSpaceCheck = ActiveTransfer() is not null;
                return Task.FromResult<RemoteSpaceInfo?>(new(1000, 0, false));
            });
        service.UploadFileAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<IProgress<TransferProgress>?>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(_ => { writes++; return Task.CompletedTask; });
        try
        {
            window.Show();
            model.FileBrowser = browser;
            await WaitForUi(window, () => window.GetVisualDescendants().OfType<FileBrowserView>()
                .Any(v => v.DataContext == browser && v.IsEffectivelyVisible));
            Task upload = browser.UploadLocalPathsAsync([path]);
            await WaitForUi(window, () => window.OwnedWindows.OfType<MessageDialog>().Any() || upload.IsCompleted);
            Assert.IsTrue(openedBeforeSpaceCheck, browser.ErrorMessage);
            var transfer = ActiveTransfer();
            Assert.IsNotNull(transfer);
            Assert.IsFalse(window.GetVisualDescendants().OfType<FileBrowserView>().Any(v => v.IsEffectivelyVisible));
            Assert.AreEqual(0, writes);
            var space = window.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.AreEqual(Strings.Get("FileBrowser_LowSpaceTitle"), space.Title);
            space.Close(true);
            await WaitForUi(window, () => window.OwnedWindows.OfType<MessageDialog>().Any() || upload.IsCompleted);
            var conflict = window.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.AreEqual(Strings.Get("Sftp_FileExistsTitle"), conflict.Title);
            Assert.AreEqual(0, writes);
            var overwrite = conflict.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, Strings.Get("Sftp_ConflictOverwrite")));
            overwrite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await upload.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(1, writes, browser.ErrorMessage);
            Assert.IsNull(browser.ErrorMessage);
            model.FileTransfer.ClearCompletedCommand.Execute().Subscribe();
            await Task.Delay(3200);
            Pump(window);
            Assert.AreSame(transfer, ActiveTransfer());
            model.FileTransfer.IsPanelVisible = false;
            Pump(window);
            Assert.IsNull(ActiveTransfer());
            Assert.IsTrue(window.GetVisualDescendants().OfType<FileBrowserView>().Any(v => v.IsEffectivelyVisible));
        }
        finally
        {
            window.ForceClose();
            browser.Detach();
            Directory.Delete(folder, true);
        }
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task TransfersFollowFilesGroupAndReactivateInPlace(bool floating) => Session.RunOnUiAsync(() =>
    {
        var host = new DockControl();
        var window = new Window { Content = host, Width = 1100, Height = 720 };
        using var workspace = new ToolWorkspace(host, new TextBox(), null);
        foreach (string name in new[] { "explorer", "quick", "recent", "files", "transfers" })
            workspace.Register(name, () => name, () => new TextBlock { Text = name }, Alignment.Bottom);
        workspace.Apply(ToolWorkspace.Default(true));
        window.Show();
        try
        {
            Pump(window);
            var files = workspace.Item("files")!;
            if (floating) workspace.Factory.FloatDockable(files);
            Pump(window);
            workspace.Show("transfers");
            Pump(window);
            var pane = workspace.Item("transfers")!;
            var group = (IDock)files.Owner!;
            Assert.AreSame(group, pane.Owner);
            Assert.AreSame(pane, group.ActiveDockable);
            workspace.Show("transfers");
            Assert.AreSame(pane, workspace.Item("transfers"));
            workspace.Show("files");
            Pump(window);
            Assert.AreSame(files, group.ActiveDockable);
            workspace.Show("transfers");
            Pump(window);
            Assert.AreSame(pane, group.ActiveDockable);
            Assert.AreEqual(floating ? 1 : 0, workspace.Capture().Windows.Count);
            Assert.IsNotNull(workspace.View("transfers")!.FindAncestorOfType<ToolPaneScrollViewer>());
            Assert.IsNull(window.GetVisualDescendants().OfType<TextBox>().First().FindAncestorOfType<ToolPaneScrollViewer>());
            if (!floating)
            {
                workspace.Factory.PinDockable(pane);
                Pump(window);
                workspace.Show("transfers");
                Pump(window);
                Assert.IsTrue(workspace.Factory.IsDockablePinned(pane, workspace.Root));
                Assert.AreSame(window, TopLevel.GetTopLevel(workspace.View("transfers")!));
                Assert.IsNotNull(workspace.View("transfers")!.FindAncestorOfType<ToolPaneScrollViewer>());
            }
            workspace.Close("transfers");
            workspace.Close("files");
            Pump(window);
            workspace.Show("transfers");
            Pump(window);
            Assert.AreEqual(Alignment.Bottom, ((Dock.Model.Controls.IToolDock)workspace.Item("transfers")!.Owner!).Alignment);
            Assert.AreEqual(0, workspace.Capture().Windows.Count);
            return Task.CompletedTask;
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task TransfersKeepRestoredGroupWhenFilesAreElsewhere() => Session.RunOnUiAsync(() =>
    {
        var host = new DockControl();
        var window = new Window { Content = host, Width = 1100, Height = 720 };
        using var workspace = new ToolWorkspace(host, new TextBox(), null);
        foreach (string name in new[] { "files", "transfers", "history" })
            workspace.Register(name, () => name, () => new TextBlock { Text = name });
        workspace.Apply(new ToolLayout
        {
            Kind = "horizontal", Children =
            [
                new() { Edge = Alignment.Left, Tabs = ["files"] },
                new() { Kind = "center" },
                new() { Edge = Alignment.Right, Tabs = ["history", "transfers"], Active = "history" }
            ]
        });
        window.Show();
        try
        {
            Pump(window);
            var history = workspace.Item("history")!;
            var group = (IDock)history.Owner!;
            Assert.AreSame(history, group.ActiveDockable);
            workspace.Show("transfers");
            Pump(window);
            Assert.AreSame(workspace.Item("transfers"), group.ActiveDockable);
            Assert.AreNotSame(workspace.Item("files")!.Owner, group);
            workspace.Close("transfers");
            Pump(window);
            workspace.Show("transfers");
            Assert.AreSame(workspace.Item("files")!.Owner, workspace.Item("transfers")!.Owner);
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task SaveRestoreFloatingPinnedAndGroupedTools() => Session.RunOnUiAsync(async () =>
    {
        var store = Substitute.For<IAppDataStore>();
        var host = new DockControl();
        var window = new Window { Content = host, Width = 1100, Height = 720 };
        var terminal = new TextBox { Text = "running" };
        using var workspace = new ToolWorkspace(host, terminal, store);
        foreach (string name in new[] { "explorer", "quick", "recent", "files", "words" })
            workspace.Register(name, () => name, () => new TextBlock { Text = name });
        workspace.Apply(ToolWorkspace.Default(true));
        window.Show();
        try
        {
            Pump(window);
            workspace.Show("recent");
            workspace.Show("words");
            Pump(window);
            workspace.Factory.PinDockable(workspace.Item("words")!);
            workspace.Factory.FloatDockable(workspace.Item("files")!);
            Pump(window);
            workspace.SaveNow();
            _ = store.Received(1).UpsertAsync("windowLayout", "toolWorkspace.v1",
                Arg.Is<ToolLayout>(layout => layout.Windows.Count == 1 && layout.Pins.Single().Id == "words"));
            var saved = workspace.Capture();
            Assert.AreEqual("words", saved.Pins.Single().Id);
            Assert.AreEqual(Alignment.Right, saved.Pins.Single().Edge);
            Assert.AreEqual(1, saved.Windows.Count);
            var json = JsonSerializer.Serialize(saved);
            Assert.IsFalse(json.Contains("running"));
            Assert.IsTrue(json.Contains("files"));
            workspace.Reset(true);
            Pump(window);
            Assert.IsFalse(workspace.IsOpen("words"));
            Assert.AreEqual(0, workspace.Capture().Windows.Count);
            var roundtrip = JsonSerializer.Deserialize<ToolLayout>(json);
            store.GetAsync<ToolLayout>("windowLayout", "toolWorkspace.v1").Returns(roundtrip);
            await workspace.RestoreAsync();
            Pump(window);
            Assert.AreEqual("words", workspace.Capture().Pins.Single().Id);
            Assert.AreEqual(1, workspace.Capture().Windows.Count);
            Assert.IsTrue(workspace.Factory.IsDockablePinned(workspace.Item("words")!, workspace.Root));
            Assert.AreSame(workspace.Item("recent"), ((IDock)workspace.Item("quick")!.Owner!).ActiveDockable);
            Assert.AreSame(window, TopLevel.GetTopLevel(terminal));
            workspace.Show("words");
            Pump(window);
            workspace.Close("words");
            workspace.Close("files");
            Pump(window);
            Assert.IsFalse(workspace.IsOpen("words"));
            Assert.IsFalse(workspace.IsOpen("files"));
            workspace.Show("files");
            Pump(window);
            Assert.IsTrue(workspace.IsOpen("files"));
            Assert.AreEqual(1, workspace.Capture().Windows.Count);
            Assert.AreSame(window, TopLevel.GetTopLevel(terminal));
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task ResetKeepsRunningToolsAndRejectsCorruptSavedGeometry() => Session.RunOnUiAsync(async () =>
    {
        var host = new DockControl();
        var store = Substitute.For<IAppDataStore>();
        var window = new Window { Content = host, Width = 950, Height = 560 };
        var live = new DockToolView();
        int opened = 0, closed = 0;
        live.Opened += (_, _) => opened++;
        live.Closed += (_, _) => closed++;
        using var workspace = new ToolWorkspace(host, new TextBox(), store);
        const string id = "monitor.some-host";
        workspace.Register(id, () => "Monitor", () => live, Alignment.Bottom, persistent: false);
        workspace.Apply(ToolWorkspace.Default(false));
        window.Show();
        try
        {
            Pump(window);
            workspace.Show(id);
            Pump(window);
            Assert.IsFalse(JsonSerializer.Serialize(workspace.Capture()).Contains("some-host"));
            var root = workspace.Root;
            store.GetAsync<ToolLayout>("windowLayout", "toolWorkspace.v1").Returns(new ToolLayout { Tabs = ["missing"] });
            await workspace.RestoreAsync();
            Assert.AreSame(root, workspace.Root);
            workspace.Reset(false);
            Pump(window);
            Assert.AreEqual(0, closed);
            Assert.IsFalse(workspace.IsOpen(id));
            workspace.Show(id);
            Pump(window);
            Assert.AreSame(live, workspace.View(id));
            Assert.AreEqual(1, opened);
            workspace.Close(id);
            Assert.AreEqual(1, closed);
            _ = store.Received().UpsertAsync("windowLayout", "toolWorkspace.v1", Arg.Any<ToolLayout>());
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task DoubleClickHeaderFloatsThenMaximizesAndRestoresTheWindow() => Session.RunOnUiAsync(() =>
    {
        var host = new DockControl();
        var window = new Window { Content = host, Width = 980, Height = 640 };
        var explorer = new TextBox { Text = "explorer" };
        using var workspace = new ToolWorkspace(host, new TextBox(), null);
        workspace.Register("explorer", () => "Explorer", () => explorer, Alignment.Left);
        workspace.Apply(ToolWorkspace.Default(false));
        window.Show();
        try
        {
            Pump(window);
            DoubleClickGrip(window);
            Assert.AreEqual(1, workspace.Capture().Windows.Count);
            var floating = (Window)TopLevel.GetTopLevel(explorer)!;
            Assert.AreNotSame(window, floating);
            try
            {
                foreach (int size in (int[])[12, 24, 14])
                {
                    MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions { UiFontSize = size });
                    Pump(floating);
                    Assert.AreEqual((double)size, explorer.FontSize);
                    UiFontSettingsTests.AssertUniformText(floating, size);
                }
            }
            finally
            {
                MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions());
                Pump(floating);
            }
            Frame(floating, "floating");
            var bounds = (floating.Position, floating.ClientSize);
            DoubleClickGrip(floating);
            Assert.AreEqual(WindowState.Maximized, floating.WindowState);
            Assert.AreSame(floating, TopLevel.GetTopLevel(explorer));
            DoubleClickGrip(floating);
            Assert.AreEqual(WindowState.Normal, floating.WindowState);
            Assert.AreEqual(bounds, (floating.Position, floating.ClientSize));
            Assert.AreSame(floating, TopLevel.GetTopLevel(explorer));
            Assert.AreEqual(1, workspace.Capture().Windows.Count);
        }
        finally
        {
            workspace.Dispose();
            window.Close();
        }
    });

    [TestMethod]
    public Task PersistAndReopenToolsAndProfileHighlights() => Session.RunOnUiAsync(async () =>
    {
        var previous = RxSchedulers.MainThreadScheduler;
        RxSchedulers.MainThreadScheduler = new AvaloniaScheduler(Dispatcher.UIThread);
        string root = Path.Combine(AppContext.BaseDirectory, "workbench-tests", Guid.NewGuid().ToString("N"));
        var profile = new SessionProfile { Name = "offline" };
        var sessions = Substitute.For<ISessionRepository>();
        sessions.GetSessionAsync(profile.Id).Returns(profile);
        sessions.GetAllSessionsAsync().Returns(new List<SessionProfile> { profile });
        var rule = new OutputRule
        {
            Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "ERR", Foreground = 1, Background = 2
        };
        var host = new DockControl();
        var window = new Window { Content = host, Width = 1100, Height = 660 };
        window.Show();
        try
        {
            using (var engine = SonnetDbTestTemplate.Open(root))
            {
                var settings = new SonnetDbSettingsService(engine);
                var snapshot = await settings.GetSettingsAsync();
                snapshot.TerminalBehavior.OutputRules = [rule];
                await settings.SaveSettingsAsync(snapshot);
                var model = new MainWindowViewModel(settingsService: settings, sessionRepository: sessions);
                var colors = model.CreateWordColors();
                var first = new VelaTerminalControl();
                var second = new VelaTerminalControl();
                foreach (var terminal in new[] { first, second })
                    model.Layout.AddDocument(new TerminalDocument(new TerminalTabViewModel(terminal) { Profile = profile }));
                var edit = TextColorDraft.Edit(profile.Id, rule);
                var error = await colors.SaveAsync(edit with { Foreground = 13, Background = null });
                Assert.IsNull(error);
                error = await colors.SaveAsync(edit with { ProfileId = Guid.NewGuid(), Foreground = 12 });
                Assert.IsNotNull(error);
                Pump(window);
                foreach (var terminal in new[] { first, second })
                {
                    var style = terminal.OutputRules.Highlights.Single(r => r.Id == rule.Id).Style;
                    Assert.AreEqual((sbyte)13, style.Foreground);
                    Assert.AreEqual((sbyte)-1, style.Background);
                }

                var extra = new TextColorDraft(profile.Id, null, "remove.me", 4, 7);
                error = await colors.SaveAsync(extra);
                Assert.IsNull(error);
                Pump(window);
                Assert.AreEqual(2, first.OutputRules.Highlights.Count);
                Assert.AreEqual(2, second.OutputRules.Highlights.Count);
                var groups = await colors.LoadAsync();
                var profileGroup = groups.Single();
                var toRemove = profileGroup.Rules.Single(r => r.Id == extra.RuleId);
                error = await colors.DeleteAsync(profileGroup, toRemove);
                Assert.IsNull(error);
                Pump(window);
                Assert.AreEqual(rule.Id, first.OutputRules.Highlights.Single().Id);
                Assert.AreEqual(rule.Id, second.OutputRules.Highlights.Single().Id);

                using var workspace = new ToolWorkspace(host, new TextBlock(), new SonnetDbAppDataStore(engine));
                workspace.Register("words", () => "Words", () => new TextBlock());
                workspace.Apply(ToolWorkspace.Default(false));
                await workspace.RestoreAsync();
                workspace.Show("words");
                Pump(window);
                workspace.Factory.PinDockable(workspace.Item("words")!);
            }

            using (var engine = SonnetDbTestTemplate.Open(root))
            {
                var settings = new SonnetDbSettingsService(engine);
                var saved = await settings.GetSettingsAsync();
                var stored = saved.TerminalBehavior.OutputRules.Single();
                Assert.AreEqual(rule.Id, stored.Id);
                Assert.AreEqual(13, stored.Foreground);
                Assert.IsNull(stored.Background);
                using var workspace = new ToolWorkspace(host, new TextBlock(), new SonnetDbAppDataStore(engine));
                workspace.Register("words", () => "Words", () => new TextBlock());
                workspace.Apply(ToolWorkspace.Default(false));
                await workspace.RestoreAsync();
                Pump(window);
                Assert.IsTrue(workspace.IsOpen("words"));
                Assert.AreEqual(Alignment.Right, workspace.Capture().Pins.Single().Edge);
            }
        }
        finally
        {
            window.Close();
            RxSchedulers.MainThreadScheduler = previous;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    });

    [TestMethod]
    public Task AllThemeSplittersAndFileNotices() => Session.RunOnUiAsync(async () =>
    {
        Application app = Application.Current!;
        var saved = app.RequestedThemeVariant;
        app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out var dark);
        app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out var light);
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var files = FileService();
        var repository = Substitute.For<ISessionRepository>();
        var profile = new SessionProfile { Name = "build-linux", Host = "test.invalid" };
        repository.GetAllSessionsAsync().Returns(new List<SessionProfile> { profile });
        var service = Substitute.For<ISettingsService>();
        var settings = new AppSettings();
        settings.TerminalBehavior.OutputRules =
        [
            new() { Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Pattern = "ERROR", Foreground = 9 }
        ];
        service.GetSettingsAsync().Returns(settings);
        service.GetStateAsync().Returns(new AppState());
        var model = new MainWindowViewModel(sftpService: files, sessionRepository: repository, settingsService: service,
            quickCommands: new QuickCommandsViewModel(Substitute.For<IQuickCommandRepository>()));
        var tree = model.Sidebar.SessionTree = new SessionTreeViewModel(repository);
        tree.Nodes.Add(new(Guid.NewGuid(), "Production", true) { IsExpanded = true });
        var terminal = new VelaTerminalControl { CursorBlink = false };
        var tab = new TerminalTabViewModel(terminal)
        {
            Profile = profile, Title = profile.Name, SessionId = Guid.NewGuid(), ConnectionStatus = SessionStatus.Connected,
            GlobalSudo = true, RemoteShellKind = RemoteShellKind.Bash
        };
        model.Layout.AddDocument(new TerminalDocument(tab));
        var window = new MainWindow { DataContext = model, Width = 1180, Height = 740 };
        var options = new SettingsViewModel(service, Substitute.For<VelaShell.Core.Services.IThemeService>())
            { SelectedSectionIndex = (int)SettingsSectionKey.Terminal };
        var settingsView = new SettingsView { DataContext = options };
        using var pane = DirectoryNavigationPane.CreateRemote(files, tab.SessionId);
        var dialog = new RemoteDirectoryPickerDialog(pane);
        var failures = new List<string>();
        try
        {
            window.Show();
            await WaitForUi(window, () => model.FileBrowser.Files.Count > 0);
            terminal.Feed("user@build-linux:~$ ls\r\nbuild  program  file.txt\r\nuser@build-linux:~$ "u8.ToArray());
            model.Commands.Execute("tools.words");
            Pump(window);
            var colors = window.GetVisualDescendants().OfType<WordColorsView>().Single();
            var connections = colors.GetVisualDescendants().OfType<TreeView>().Single();
            ((TreeViewItem)connections.Items[0]!).IsExpanded = true;
            var browser = model.FileBrowser;
            browser.TransferSink = null;
            browser.IsVisible = true;
            await WaitForUi(window, () => window.GetVisualDescendants().OfType<FileBrowserView>().Any());
            var program = new RemoteFileInfoViewModel(new RemoteFileInfo
            {
                Name = "program", FullPath = "/home/user/program", Size = 4096, Permissions = "-rwxr-xr-x",
                IsExecutableFile = true, IsDirectory = false, Owner = "user", Group = "user", LastModified = DateTime.UnixEpoch
            });
            settingsView.Show();
            dialog.Show();
            await dialog.InitializeAsync(null, "/home/user");
            pane.InputPath = "/home/user/new/sub";
            pane.ReportError(Strings.Format("Sftp_CreateAfterConfirm", pane.InputPath));
            try
            {
                foreach (int size in (int[])[12, 18, 24])
                {
                    MainWindow.ApplyUiFontTokens(app, new AppearanceOptions { UiFontSize = size });
                    foreach (var (view, name) in new (Window, string)[]
                             { (window, "files"), (dialog, "picker"), (settingsView, "settings") })
                    {
                        Pump(view);
                        Frame(view, $"{name}-font-{size}");
                        UiFontSettingsTests.AssertUniformText(view, size);
                    }
                }
            }
            finally
            {
                MainWindow.ApplyUiFontTokens(app, settings.Appearance);
            }

            foreach (var theme in UiThemeCatalog.All)
            {
                ThemeTokenApplier.Apply(app, theme);
                app.RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
                TerminalSettingsApplier.Apply(terminal, settings, theme);
                double scale = theme.Id switch { "nord" => 1.25, "sakura" => 1.5, "one-dark" => 2, _ => 1 };
                window.SetRenderScaling(scale);
                settingsView.SetRenderScaling(scale);
                dialog.SetRenderScaling(scale);
                Pump(settingsView);
                Pump(dialog);
                var toggle = settingsView.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "GlobalSudoCheckBox");
                Assert.IsTrue(toggle.IsEffectivelyVisible && toggle.IsChecked == true);
                Assert.AreEqual(Strings.Get("SetTerm_GlobalSudo"), toggle.Content);
                Assert.IsTrue(dialog.ConfirmButton.IsEnabled);
                Frame(settingsView, theme.Id + "-settings");
                Frame(dialog, theme.Id + "-picker");
                await browser.CopyDroppedAsync([program], "/home/user/build");
                browser.SelectedFiles.Clear();
                if (!browser.Files.Contains(program)) browser.Files.Add(program);
                browser.SelectedFiles.Add(program);
                Pump(window);
                Frame(window, theme.Id + "-success");
                var view = window.GetVisualDescendants().OfType<FileBrowserView>().Single();
                Assert.IsTrue(view.FindControl<Button>("RunSelectedFileButton")!.IsEffectivelyVisible);
                Assert.IsFalse(view.FindControl<CheckBox>("RunWithSudoCheckBox")!.IsEffectivelyVisible);
                CheckNotice("SuccessNotice");
                browser.ErrorMessage = Strings.Get("Sftp_CopyDirectorySameSource");
                Pump(window);
                CheckNotice("ErrorNotice");
                var bars = window.GetVisualDescendants().OfType<ProportionalStackPanelSplitter>()
                    .Where(bar => bar.IsEffectivelyVisible && bar.Bounds.Width > 0 && bar.Bounds.Height > 0).ToArray();
                Assert.IsTrue(bars.Any(b => b.Bounds.Width > b.Bounds.Height));
                Assert.IsTrue(bars.Any(b => b.Bounds.Width < b.Bounds.Height));
                foreach (var bar in bars)
                {
                    bool vertical = bar.Bounds.Height > bar.Bounds.Width;
                    Point Middle() => bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value;
                    var start = Middle();
                    var idle = Sample();
                    window.MouseMove(start);
                    Pump(window);
                    var hover = Sample();
                    bool over = bar.IsPointerOver;
                    if (vertical && bar.Bounds.Height == bars.Max(b => b.Bounds.Height)) Frame(window, theme.Id + "-hover");
                    var end = start + (vertical ? new Point(8, 0) : new Point(0, 8));
                    window.MouseDown(start, MouseButton.Left);
                    window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                    Pump(window);
                    var drag = Sample();
                    if (bar == bars[0]) Frame(window, theme.Id + "-drag");
                    var moved = Middle();
                    window.MouseMove(start, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(start, MouseButton.Left);
                    window.MouseMove(new Point(100, 100));
                    Pump(window);
                    var released = Sample();
                    if (!over || idle == hover || hover == drag || drag != Color.Parse(theme.Palette.Accent) || idle != released || moved == start)
                        failures.Add($"{theme.Id} {bar.Bounds} over={over} moved={moved != start} {idle} -> {hover} -> {drag} -> {released} {bar.Classes}");
                    Color Sample()
                    {
                        using var frame = window.CaptureRenderedFrame()!;
                        var (r, g, b, a) = DialogTitleBarAssert.Pixel(frame, Middle() * scale);
                        return Color.FromArgb(a, r, g, b);
                    }
                }
                void CheckNotice(string name)
                {
                    var notice = view.FindControl<Border>(name)!;
                    Assert.IsTrue(notice.IsEffectivelyVisible);
                    var fg = ((ISolidColorBrush)((TextBlock)notice.Child!).Foreground!).Color;
                    var bg = ((ISolidColorBrush)notice.Background!).Color;
                    double ratio = TextSelectionContrast.Ratio(fg.ToUInt32(), bg.ToUInt32());
                    if (ratio < TextSelectionContrast.MinimumContrast)
                        failures.Add($"{theme.Id} {name} {fg} on {bg} {ratio:F2}");
                }
            }
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            dialog.Close();
            settingsView.Close();
            window.ForceClose();
            if (dark is not null) app.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;
            else app.Resources.ThemeDictionaries.Remove(ThemeVariant.Dark);
            if (light is not null) app.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
            else app.Resources.ThemeDictionaries.Remove(ThemeVariant.Light);
            app.RequestedThemeVariant = saved;
        }
    });

    [TestMethod]
    [DataRow(1.0, false)]
    [DataRow(1.25, false)]
    [DataRow(1.5, false)]
    [DataRow(2.0, false)]
    [DataRow(1.0, true)]
    [DataRow(1.25, true)]
    [DataRow(1.5, true)]
    [DataRow(2.0, true)]
    public Task WorkbenchTextTracksOneUiSize(double scale, bool light) => Session.RunOnUiAsync(async () =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var repo = Substitute.For<IQuickCommandRepository>();
        var data = new QuickCommandData
        {
            Groups = QuickCommandGroupCatalog.CreateSystemGroups(),
            Commands = [new() { Name = "network", CommandText = "netstat -lnp" }],
        };
        repo.LoadAsync(Arg.Any<CancellationToken>()).Returns(new QuickCommandLoadResult(data));
        var quick = new QuickCommandsViewModel(repo);
        await quick.LoadAsync();
        var model = new MainWindowViewModel(quickCommands: quick);
        var tree = model.Sidebar.SessionTree = new SessionTreeViewModel(Substitute.For<ISessionRepository>());
        tree.Nodes.Add(new(Guid.NewGuid(), "user@demo", false));
        var window = new MainWindow { DataContext = model, Width = 1440, Height = 860,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Pump(window);
            var menu = window.GetVisualDescendants().OfType<Menu>().Single();
            Assert.AreEqual(8, menu.Items.Count);
            foreach (int size in (int[])[12, 9, 14, 18, 24])
            {
                MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions { UiFontSize = size });
                Pump(window);
                Frame(window, $"ui-{scale}-{(light ? "light" : "dark")}-{size}");
                UiFontSettingsTests.AssertUniformText(window, size);
                foreach (var item in menu.Items.OfType<MenuItem>())
                {
                    Assert.AreEqual((double)size, item.FontSize);
                }
                var labels = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToList();
                Assert.Contains(t => t.Text == "user@demo", labels);
                Assert.Contains(t => t.Name == "PART_Title", labels);
            }

            var terminal = new VelaTerminalControl { CursorBlink = false, FontSize = 17 };
            var tab = new TerminalTabViewModel(terminal) { Title = "terminal", ConnectionStatus = SessionStatus.Connected };
            model.Layout.AddDocument(new TerminalDocument(tab));
            Pump(window);
            MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions { UiFontSize = 12 });
            Pump(window);
            Assert.AreEqual(17d, terminal.FontSize);
            terminal.AdjustFontSize(1);
            Assert.AreEqual(18d, terminal.FontSize);
            UiFontSettingsTests.AssertUniformText(window, 12);
        }
        finally
        {
            window.ForceClose();
            MainWindow.ApplyUiFontTokens(Application.Current!, new AppearanceOptions());
        }
    });

    private static void DoubleClickGrip(Window window)
    {
        Pump(window);
        var header = window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "PART_Grip");
        // 无头窗口最大化后坐标可能不变，两次双击错开位置，避免识别成连续四击。
        var x = window.WindowState == WindowState.Maximized ? 45 : 25;
        var point = header.TranslatePoint(new Point(x, header.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        for (int i = 0; i < 2; i++)
        {
            window.MouseDown(point, MouseButton.Left);
            if (window.IsVisible) window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Frame(TopLevel window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.IsNotNull(frame);
        if (Environment.GetEnvironmentVariable("VELA_WORKBENCH_FRAMES") is { } path)
            frame.Save(Path.Combine(path, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
