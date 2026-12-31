using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NSubstitute;
using ReactiveUI.Primitives;
using VelaShell.Core.Data;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;
using VelaShell.Core.Ssh;
using VelaShell.Docking;
using VelaShell.Infrastructure.Persistence;
using VelaShell.Services;
using VelaShell.Terminal.Rendering;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

/// <summary>文件栏当前目录到关联终端的单次切换:普通 SSH、实际按钮、输入保护、发送字节与会话归属。</summary>
[TestClass]
[TestCategory("FileBrowser")]
public sealed class FileBrowserTerminalDirectoryTests
{
    private const string Prompt = "\e]133;A\e\\$ \e]133;B\e\\";
    private static HeadlessUnitTestSession Session => HeadlessUnitTestSession.GetOrStartForAssembly(typeof(FileBrowserTerminalDirectoryTests).Assembly);

    [TestMethod]
    [DataRow("/srv/it's here", "utf-8", RemoteShellKind.Bash, "cd '/srv/it'\\''s here'")]
    [DataRow("/srv/报", "utf-8", RemoteShellKind.Bash, "cd \"$(printf '/srv/\\346\\212\\245')\"")]
    [DataRow("/srv/报", "gbk", RemoteShellKind.Bash, "cd \"$(printf '/srv/\\261\\250')\"")]
    [DataRow("/srv/报", "utf-8", RemoteShellKind.Fish, "cd (printf '/srv/\\346\\212\\245')")]
    public Task CommandUsesCurrentDirectoryAndSessionEncoding(string path, string encoding, RemoteShellKind shell, string expected) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            scenario.Control.SetEncoding(Encoding.GetEncoding(encoding));
            scenario.Tab.RemoteShellKind = shell;
            scenario.Pane.CurrentPath = path;
            await scenario.Pane.BeginPathEditCommand.Execute().FirstAsync();
            scenario.Pane.PathEditText = "/uncommitted-draft";
            scenario.Pane.SelectedFiles.Add(new(new RemoteFileInfo
            {
                Name = "selected", FullPath = "/selected", IsDirectory = true, Size = 0,
                Permissions = "drwxr-xr-x", LastModified = DateTime.UnixEpoch, Owner = "u", Group = "g",
            }));
            Feed(scenario.Control, "$ ");
            var flags = new List<(bool Suppressed, bool Programmatic)>();
            scenario.Control.TypedInput += _ => flags.Add((scenario.Tab.IsSyncForwardSuppressed, scenario.Tab.IsProgrammaticInput));

            await scenario.Pane.SyncDirectoryToTerminalCommand.Execute().FirstAsync();

            Assert.AreEqual(expected + "\r", Sent(scenario));
            Assert.AreEqual(2, scenario.Sent.Count, "命令正文和一次 Enter,没有附加输入。");
            Assert.AreSequenceEqual([(true, true), (true, true)], flags);
            Assert.IsFalse(scenario.Pane.FollowTerminal);
            Assert.IsEmpty(scenario.Host.Toasts.Toasts);
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    [DataRow("running")]
    [DataRow("echoed-input")]
    [DataRow("alternate-screen")]
    [DataRow("unacknowledged-input")]
    [DataRow("unknown-input")]
    [DataRow("continuation")]
    public Task CommandDoesNotWriteIntoAnUnreadyTerminal(string state) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            Feed(scenario.Control, Prompt);
            switch (state)
            {
                case "running": Feed(scenario.Control, "cat\r\n\e]133;C\e\\"); break;
                case "echoed-input": Feed(scenario.Control, "git st"); break;
                case "alternate-screen": Feed(scenario.Control, "\e[?1049h"); break;
                case "unacknowledged-input": scenario.Control.WriteInput(Encoding.UTF8.GetBytes("git st")); break;
                case "unknown-input": scenario.Control.WriteInput(Encoding.ASCII.GetBytes("\e[A")); break;
                case "continuation": Feed(scenario.Control, "echo '\r\n> \e]133;B\e\\"); break;
            }
            scenario.Sent.Clear();

            await scenario.Pane.SyncDirectoryToTerminalCommand.Execute().FirstAsync();

            Assert.IsEmpty(scenario.Sent);
            Assert.AreEqual(Strings.Get("Sftp_SyncDirectoryToTerminalNotIdle"), scenario.Host.Toasts.Toasts.Single().Message);
            SelectProgram(scenario.Pane);
            scenario.Pane.RunWithSudo = true;
            await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
            Assert.IsEmpty(scenario.Sent, "运行程序也必须经过同样的输入检查。");
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PlainSshAndDirectoryReportingOnlyCanChangeDirectory(bool reportDirectory) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            Feed(scenario.Control, reportDirectory ? "\e]7;file://test.invalid/home/u\e\\$ " : "$ ");
            await scenario.Pane.SyncDirectoryToTerminalCommand.Execute().FirstAsync();
            Assert.AreEqual("cd '/srv/app'\r", Sent(scenario));
            Assert.IsEmpty(scenario.Host.Toasts.Toasts);
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    [DataRow("/srv/new\nline")]
    [DataRow("/srv/escape\u001b")]
    public Task ControlCharactersAreNeverSent(string directory) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            Feed(scenario.Control, Prompt);
            scenario.Pane.CurrentPath = directory;
            await scenario.Pane.SyncDirectoryToTerminalCommand.Execute().FirstAsync();
            Assert.IsEmpty(scenario.Sent);
            Assert.AreEqual(Strings.Get("Sftp_SyncDirectoryToTerminalUnsafePath"), scenario.Host.Toasts.Toasts.Single().Message);
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    [DataRow("detached")]
    [DataRow("disconnected")]
    [DataRow("reconnected-session")]
    public Task OldOrDisconnectedPaneCannotSend(string state) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            Feed(scenario.Control, Prompt);
            Action<string> oldCallback = scenario.Pane.SyncDirectoryToTerminal!;
            SelectProgram(scenario.Pane);
            Action<RemoteFileInfoViewModel, bool> oldRun = scenario.Pane.RunFileInTerminal!;
            RemoteFileInfoViewModel file = scenario.Pane.SelectedFiles.Single();
            switch (state)
            {
                case "detached": scenario.Pane.Detach(); break;
                case "disconnected": scenario.Tab.ConnectionStatus = SessionStatus.Disconnected; break;
                case "reconnected-session": scenario.Tab.SessionId = Guid.NewGuid(); break;
            }
            oldCallback("/srv/old");
            oldRun(file, true);
            await scenario.Pane.SyncDirectoryToTerminalCommand.Execute().FirstAsync();
            await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
            Assert.IsEmpty(scenario.Sent);
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    public Task CachedPaneTargetsItsOwnerAndDoesNotOpenAnotherTab() => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        var otherControl = new VelaTerminalControl();
        var other = Tab(otherControl);
        try
        {
            scenario.Tab.JoinSyncChannel(SyncInputChannel.A);
            other.JoinSyncChannel(SyncInputChannel.A);
            var otherSent = new List<byte[]>();
            otherControl.TypedInput += otherSent.Add;
            scenario.Host.Layout.AddDocument(new TerminalDocument(other));
            Assert.AreSame(other, scenario.Host.ActiveTerminalTab);
            Feed(scenario.Control, Prompt);
            int focusRequests = 0;
            scenario.Host.TerminalFocusRequested += (_, _) => focusRequests++;
            int count = scenario.Host.TerminalTabs.Count();

            await scenario.Pane.SyncDirectoryToTerminalCommand.Execute().FirstAsync();

            Assert.AreEqual("cd '/srv/app'\r", Sent(scenario));
            Assert.IsEmpty(otherSent);
            Assert.AreSame(scenario.Tab, scenario.Host.ActiveTerminalTab);
            Assert.AreEqual(count, scenario.Host.TerminalTabs.Count());
            Assert.AreEqual(1, focusRequests);
        }
        finally { await scenario.Tab.DisposeAsync(); await other.DisposeAsync(); }
    });

    [TestMethod]
    [DataRow("dark", 1.0)]
    [DataRow("dark", 1.5)]
    [DataRow("dark", 2.0)]
    [DataRow("light", 1.0)]
    [DataRow("light", 1.5)]
    [DataRow("light", 2.0)]
    public Task NavigationAndTerminalActionsPrecedePathAndRunOnlyTheSelectedProgram(string themeId, double scale) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        Application app = Application.Current!;
        ThemeVariant? requested = app.RequestedThemeVariant;
        app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out IThemeVariantProvider? dark);
        app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out IThemeVariantProvider? light);
        UiTheme theme = UiThemeCatalog.Get(themeId);
        ThemeTokenApplier.Apply(app, theme);
        app.RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        var view = new FileBrowserView { DataContext = scenario.Pane };
        var status = new StatusBarView { DataContext = scenario.Host.StatusBar };
        DockPanel.SetDock(status, Avalonia.Controls.Dock.Bottom);
        var window = new Window { Content = new DockPanel { Children = { status, view } }, Width = 1200, Height = 320 };
        try
        {
            scenario.Pane.IsVisible = true;
            scenario.Pane.UploadDirectoryService.GetSpaceAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<RemoteSpaceInfo?>(new((215UL << 30) / 10, (198UL << 30) / 10, false)));
            await scenario.Pane.RefreshSilentlyAsync();
            window.Show(); window.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var space = status.FindControl<TextBlock>("RemoteFreeSpaceText")!;
            Assert.IsTrue(space.IsEffectivelyVisible && space.Bounds.Width > 0);
            Assert.AreEqual(scenario.Pane.FreeSpaceText, space.Text);
            Assert.IsFalse(view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == space.Text));
            Button button = view.FindControl<Button>("SyncDirectoryToTerminalButton")!;
            var toolbar = (Panel)button.Parent!;
            Button back = view.FindControl<Button>("RemoteBackButton")!;
            Button forward = view.FindControl<Button>("RemoteForwardButton")!;
            CheckBox sudo = view.FindControl<CheckBox>("RunWithSudoCheckBox")!;
            Button run = view.FindControl<Button>("RunSelectedFileButton")!;
            Assert.AreSame(back, toolbar.Children[0]);
            Assert.AreSame(forward, toolbar.Children[1]);
            Assert.AreSame(button, toolbar.Children[2]);
            Assert.AreSame(sudo, toolbar.Children[3]);
            Assert.AreSame(run, toolbar.Children[4]);
            Button edit = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == scenario.Pane.BeginPathEditCommand);
            Button copy = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == scenario.Pane.CopyCurrentPathCommand);
            Assert.AreSame(edit.Parent, copy.Parent);
            Assert.IsTrue(edit.Bounds.Right <= copy.Bounds.X);
            Assert.AreSame(scenario.Pane.GoBackCommand, back.Command);
            Assert.AreSame(scenario.Pane.GoForwardCommand, forward.Command);
            AssertArrows();
            Assert.IsFalse(sudo.IsEffectivelyVisible || run.IsEffectivelyVisible);
            Assert.AreEqual(24, button.Bounds.Width);
            Assert.AreEqual(24, button.Bounds.Height);
            Assert.AreEqual(Strings.Get("Sftp_SyncDirectoryToTerminal"), AutomationProperties.GetName(button));
            Assert.IsNotNull(ToolTip.GetTip(button));
            Assert.IsTrue(button.IsVisible);
            Assert.IsTrue(button.IsEnabled);
            Assert.AreSame(scenario.Pane.SyncDirectoryToTerminalCommand, button.Command);
            var list = view.FindControl<ListBox>("FileList")!;
            var program = new RemoteFileInfoViewModel(Entry("program"));
            var notes = new RemoteFileInfoViewModel(Entry("notes.txt", executable: true));
            scenario.Pane.Files.Add(program);
            scenario.Pane.Files.Add(notes);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Click(window, (ListBoxItem)list.ContainerFromItem(program)!);
            Assert.AreSame(program, scenario.Pane.SelectedFiles.Single());
            Assert.IsTrue(sudo.IsEffectivelyVisible && run.IsEffectivelyVisible);
            Assert.AreEqual(false, sudo.IsChecked);
            Assert.AreEqual(Strings.Get("Sftp_RunFile"), AutomationProperties.GetName(run));
            Assert.AreEqual(Strings.Get("Sftp_RunFileSudoTip"), AutomationProperties.GetName(sudo));
            Assert.AreEqual("S", sudo.Content);
            Assert.AreEqual(10d, run.Bounds.X - sudo.Bounds.Right, 0.01);
            Assert.AreEqual(24, run.Bounds.Width);
            Assert.AreEqual(24, run.Bounds.Height);
            Click(window, sudo);
            Assert.IsTrue(scenario.Pane.RunWithSudo);
            Button upload = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == scenario.Pane.UploadCommand);
            double uploadX = upload.TranslatePoint(default, window)!.Value.X;
            Assert.IsTrue(run.TranslatePoint(new Point(24, 0), window)!.Value.X < edit.TranslatePoint(default, window)!.Value.X);
            Assert.IsTrue(copy.TranslatePoint(new Point(24, 0), window)!.Value.X < uploadX);
            window.MouseMove(new Point(10, 100));
            Dispatcher.UIThread.RunJobs();
            CaptureToolbar(window, $"file-browser-terminal-{themeId}-{scale:0.0}");
            Feed(scenario.Control, "\e]7;file://test.invalid/srv/app/\a$ ");
            Click(window, run);
            Assert.AreEqual("sudo './program'\r", Sent(scenario));
            Assert.IsTrue(scenario.Pane.RunWithSudo, "运行后仍选中同一文件。");

            const string longPath = "/srv/projects/application/releases/testing/packages/current/startup/bin";
            scenario.Pane.CurrentPath = longPath;
            window.Width = 850;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            double right = run.TranslatePoint(new Point(24, 0), window)!.Value.X;
            Assert.IsTrue(right <= upload.TranslatePoint(default, window)!.Value.X && right > 24);
            Assert.IsTrue(upload.TranslatePoint(default, window)!.Value.X < window.Bounds.Width);
            Assert.IsTrue(right < edit.TranslatePoint(default, window)!.Value.X);
            Assert.IsTrue(copy.TranslatePoint(new Point(24, 0), window)!.Value.X <= upload.TranslatePoint(default, window)!.Value.X);
            AssertArrows();
            Assert.IsTrue(forward.Bounds.Right <= sudo.Bounds.X);
            CaptureToolbar(window, $"file-browser-long-{themeId}-{scale:0.0}");
            Click(window, (ListBoxItem)list.ContainerFromItem(notes)!);
            Assert.IsFalse(run.IsEffectivelyVisible || sudo.IsEffectivelyVisible);
            Assert.AreEqual(true, sudo.IsChecked);
            Click(window, (ListBoxItem)list.ContainerFromItem(program)!);
            Assert.IsTrue(run.IsEffectivelyVisible && sudo.IsEffectivelyVisible && sudo.IsChecked == true);
            scenario.Pane.GlobalSudo = true;
            scenario.Pane.RunWithSudo = true;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.IsTrue(run.IsEffectivelyVisible);
            Assert.IsFalse(sudo.IsEffectivelyVisible);
            AssertArrows();
            Assert.IsTrue(forward.Bounds.Right <= run.Bounds.X);
            Assert.AreEqual(false, sudo.IsChecked);
            if (scale == 1)
            {
                scenario.Pane.ErrorMessage = Strings.Get("Sftp_CopyDirectorySameSource");
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                CaptureToolbar(window, $"global-sudo-{themeId}");
                scenario.Pane.ErrorMessage = null;
            }
            scenario.Pane.GlobalSudo = false;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.IsTrue(sudo.IsEffectivelyVisible);
            Assert.AreEqual(false, sudo.IsChecked);
            Click(window, (ListBoxItem)list.ContainerFromItem(notes)!);
            scenario.Pane.CurrentPath = "/srv/app";
            window.Width = 1200;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            if (scale == 1) CaptureToolbar(window, $"file-browser-text-{themeId}");
            scenario.Sent.Clear();
            Feed(scenario.Control, "\r\n$ ");
            Click(window, button);
            Assert.AreEqual("cd '/srv/app'\r", Sent(scenario));

            // 在长路径下实际命中两个箭头，检查被裁剪的面包屑没有挡住它们。
            window.Width = 850;
            await scenario.Pane.NavigateToAsync("/previous");
            await scenario.Pane.NavigateToAsync(longPath);
            await scenario.Pane.NavigateToAsync("/next");
            var at = list.TranslatePoint(new Point(50, 80), window)!.Value;
            window.MouseDown(at, MouseButton.XButton1);
            window.MouseUp(at, MouseButton.XButton1);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.AreEqual(longPath, scenario.Pane.CurrentPath);
            Assert.IsTrue(back.IsEffectivelyEnabled && forward.IsEffectivelyEnabled);
            AssertArrows();
            CaptureToolbar(window, $"file-browser-history-{themeId}-{scale:0.0}");
            Click(window, forward);
            Assert.AreEqual("/next", scenario.Pane.CurrentPath);
            Click(window, back);
            Assert.AreEqual(longPath, scenario.Pane.CurrentPath);

            scenario.Pane.Detach();
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.IsFalse(button.IsVisible, "未关联终端的文件面板隐藏按钮。");

            void AssertArrows()
            {
                Assert.IsTrue(back.Bounds.Right <= forward.Bounds.X && forward.Bounds.Right <= button.Bounds.X);
                Assert.AreEqual(14, back.TranslatePoint(default, view)!.Value.X, 1);
                foreach (var arrow in new[] { back, forward })
                {
                    Assert.IsTrue(arrow.IsEffectivelyVisible);
                    Assert.AreEqual(new Size(24, 24), arrow.Bounds.Size);
                    var origin = arrow.TranslatePoint(default, window)!.Value;
                    Assert.IsTrue(origin.X >= 0 && origin.X + 24 <= window.Bounds.Width);
                    Assert.IsTrue(arrow.Classes.Contains("history-btn"));
                }
            }
        }
        finally
        {
            window.Close(); await scenario.Tab.DisposeAsync();
            if (dark is not null) app.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;
            else app.Resources.ThemeDictionaries.Remove(ThemeVariant.Dark);
            if (light is not null) app.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
            else app.Resources.ThemeDictionaries.Remove(ThemeVariant.Light);
            app.RequestedThemeVariant = requested;
        }
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task RunUsesTheOwningTerminalWithoutBroadcastOrExtraEnter(bool sudo) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        var other = Tab(new VelaTerminalControl());
        try
        {
            scenario.Tab.JoinSyncChannel(SyncInputChannel.A);
            other.JoinSyncChannel(SyncInputChannel.A);
            scenario.Host.Layout.AddDocument(new TerminalDocument(other));
            int focus = 0;
            scenario.Host.TerminalFocusRequested += (_, _) => focus++;
            var flags = new List<bool>();
            scenario.Control.TypedInput += _ => flags.Add(scenario.Tab.IsSyncForwardSuppressed);
            SelectProgram(scenario.Pane, "start me");
            scenario.Pane.RunWithSudo = sudo;
            Feed(scenario.Control, "$ ");
            await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
            string cd = Sent(scenario);
            Assert.StartsWith("cd '/srv/app'; printf ", cd);
            Assert.EndsWith("\r", cd);
            Assert.AreEqual(2, scenario.Sent.Count);
            string receipt = Receipt(scenario);
            Feed(scenario.Control, cd + "\r\n\e]633;P;VelaCd=old:0\a" + receipt[..10]);
            Assert.AreEqual(cd, Sent(scenario));
            Feed(scenario.Control, receipt[10..] + "$ ");
            Feed(scenario.Control, receipt);
            Assert.AreEqual(cd + (sudo ? "sudo " : "") + "'./start me'\r", Sent(scenario));
            Assert.AreSequenceEqual([true, true, true, true], flags);
            Assert.AreSame(scenario.Tab, scenario.Host.ActiveTerminalTab);
            Assert.AreEqual(2, scenario.Host.TerminalTabs.Count());
            Assert.AreEqual(1, focus);
        }
        finally { await scenario.Tab.DisposeAsync(); await other.DisposeAsync(); }
    });

    [TestMethod]
    public Task ChangingSelectionKeepsSudoAndInvalidatesOldRows() => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            FileBrowserViewModel pane = scenario.Pane;
            SelectProgram(pane);
            RemoteFileInfoViewModel original = pane.SelectedFiles.Single();
            pane.RunWithSudo = true;
            var script = new RemoteFileInfoViewModel(Entry("script"));
            pane.Files.Add(script);
            Assert.IsTrue(pane.RunWithSudo, "无关条目加入列表不改变当前文件的勾选状态。");
            pane.SelectedFiles[0] = script;
            Assert.IsTrue(pane.CanRunSelectedFile);
            Assert.IsTrue(pane.RunWithSudo);
            pane.RunFileInTerminal!(original, true);
            pane.SelectedFiles.Add(original);
            Assert.IsFalse(pane.CanRunSelectedFile);
            Assert.IsTrue(pane.RunWithSudo);
            await pane.RunSelectedFileCommand.Execute().FirstAsync();
            pane.SelectedFiles.Remove(original);
            Assert.IsTrue(pane.CanRunSelectedFile);
            pane.SelectedFiles.Clear();
            Assert.IsFalse(pane.CanRunSelectedFile);
            Assert.IsTrue(pane.RunWithSudo);
            pane.SelectedFiles.Add(script);
            pane.Files.Remove(script);
            Assert.IsFalse(pane.CanRunSelectedFile);
            await pane.RunSelectedFileCommand.Execute().FirstAsync();
            Assert.IsEmpty(scenario.Sent);
            pane.Detach();
            Assert.IsFalse(pane.CanRunSelectedFile);
            var standalone = new FileBrowserViewModel(null, Guid.Empty);
            SelectProgram(standalone);
            Assert.IsFalse(standalone.CanRunSelectedFile);
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    public Task RefreshReevaluatesExecutionForRestoredSelection() => Session.RunOnUiAsync(async () =>
    {
        var files = new List<RemoteFileInfo> { Entry("app") };
        Scenario scenario = Create(files);
        try
        {
            FileBrowserViewModel pane = scenario.Pane;
            await pane.RefreshCommand.Execute().FirstAsync();
            pane.SelectedFiles.Add(pane.Files.Single(f => f.Name == "app"));
            Assert.IsTrue(pane.CanRunSelectedFile);
            pane.RunWithSudo = true;
            files[0] = Entry("app", executable: false);
            await pane.RefreshSilentlyAsync();
            Assert.AreEqual("app", pane.SelectedFiles.Single().Name);
            Assert.IsFalse(pane.CanRunSelectedFile);
            Assert.IsTrue(pane.RunWithSudo);
            files[0] = Entry("app");
            await pane.RefreshSilentlyAsync();
            Assert.IsTrue(pane.CanRunSelectedFile);
            pane.FilterText = "unrelated";
            Assert.IsFalse(pane.CanRunSelectedFile);
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    [DataRow("bad\nname", RemoteShellKind.Bash, "Sftp_RunFileUnsafePath")]
    [DataRow("control\u001b", RemoteShellKind.Bash, "Sftp_RunFileUnsafePath")]
    [DataRow("../other", RemoteShellKind.Bash, "Sftp_RunFileUnsafePath")]
    [DataRow("program", RemoteShellKind.NonPosix, "Sftp_RunFileUnsupportedShell")]
    public Task RunRejectsUnsafeNamesAndUnsupportedShells(string name, RemoteShellKind shell, string message) =>
        Session.RunOnUiAsync(async () =>
        {
            Scenario scenario = Create();
            try
            {
                scenario.Tab.RemoteShellKind = shell;
                SelectProgram(scenario.Pane, name);
                await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
                Assert.IsEmpty(scenario.Sent);
                Assert.AreEqual(Strings.Get(message), scenario.Host.Toasts.Toasts.Single().Message);
            }
            finally { await scenario.Tab.DisposeAsync(); }
        });

    [TestMethod]
    [DataRow("app", true)]
    [DataRow(".app", true)]
    [DataRow("app.sh", false)]
    [DataRow("app.exe", false)]
    [DataRow("lib.so.1", false)]
    [DataRow(".app.conf", false)]
    [DataRow("app.测试-1", false)]
    public Task SuffixIsCheckedOnFileNameOnly(string name, bool visible) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            SelectProgram(scenario.Pane, name);
            Assert.AreEqual(visible, scenario.Pane.CanRunSelectedFile);
            if (!visible)
            {
                await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
                Assert.IsEmpty(scenario.Sent);
            }
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    public Task SudoFollowsOnlySavedProfilesAcrossSessions() => Session.RunOnUiAsync(async () =>
    {
        var disk = new UploadMemoryStore();
        Guid id = Guid.NewGuid();
        foreach ((Guid profile, bool saved, bool initial, bool next) in new[]
        {
            (id, true, false, true), (Guid.NewGuid(), true, false, false),
            (id, false, false, true), (id, false, false, false),
            (id, true, true, false), (id, true, false, false),
        })
        {
            Scenario scenario = Create(profileId: profile, store: disk, saved: saved);
            try
            {
                Assert.AreEqual(initial, scenario.Pane.RunWithSudo);
                scenario.Pane.RunWithSudo = next;
                scenario.Pane.CurrentPath = "/another";
                Assert.AreEqual(next, scenario.Pane.RunWithSudo);
                scenario.Pane.Detach();
            }
            finally { await scenario.Tab.DisposeAsync(); }
        }
    });

    [TestMethod]
    public Task GlobalSudo_ClearsLatePreferences_AndLeavesCdReceiptUnprivileged() => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            var preference = new FileRunPreference(new UploadMemoryStore(), Guid.NewGuid());
            preference.Set(true);
            scenario.Tab.GlobalSudo = scenario.Pane.GlobalSudo = true;
            scenario.Pane.BindSudo(preference);
            await preference.Pending;
            Assert.IsFalse(preference.Enabled || scenario.Pane.RunWithSudo);
            SelectProgram(scenario.Pane, "-demo");
            Feed(scenario.Control, "$ ");
            await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
            string cd = Sent(scenario);
            Assert.StartsWith("cd '/srv/app'; printf ", cd);
            Assert.DoesNotContain("sudo", cd);
            Feed(scenario.Control, cd + "\r\n" + Receipt(scenario) + "$ ");
            Assert.AreEqual(cd + "sudo './-demo'\r", Sent(scenario));
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    public Task GlobalSudo_QuickCommandsAndReruns_AreElevatedOnlyOnSsh() => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            scenario.Tab.GlobalSudo = true;
            scenario.Tab.TrySendCommandText("id", true);
            scenario.Tab.TryRerunCommand("sudo whoami");
            scenario.Tab.TryRerunCommand("ls");
            scenario.Tab.RemoteShellKind = RemoteShellKind.NonPosix;
            scenario.Tab.TryRerunCommand("dir");
            scenario.Tab.GlobalSudo = false;
            scenario.Tab.RemoteShellKind = RemoteShellKind.Bash;
            scenario.Tab.TryRerunCommand("id");
            Assert.AreEqual("sudo id\rsudo whoami\rsudo ls\rdir\rid\r", Sent(scenario));
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    public Task GlobalSudo_TypedPipelineWrapsTheVerifiedLineWithoutReplayingIt() => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            scenario.Tab.GlobalSudo = true;
            Feed(scenario.Control, "$ id | cat");
            scenario.Control.WriteInput(Encoding.UTF8.GetBytes("id | cat"));
            scenario.Sent.Clear();
            scenario.Tab.PrefixTypedCommand(scenario.Control);
            Assert.AreEqual("\u0001sudo -- bash -c '\u0005'", Sent(scenario));
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    [DataRow("$ id", "id", true)]
    [DataRow("$ cd /tmp", "cd /tmp", false)]
    [DataRow("Password: ", "secret", false)]
    [DataRow("$ sudo id", "sudo id", false)]
    [DataRow("$ id", "different", false)]
    public Task GlobalSudo_TypedLineRequiresMatchingPromptEcho(string line, string input, bool insert) =>
        Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            scenario.Tab.GlobalSudo = true;
            Feed(scenario.Control, line);
            scenario.Control.WriteInput(Encoding.UTF8.GetBytes(input));
            scenario.Sent.Clear();
            scenario.Tab.PrefixTypedCommand(scenario.Control);
            Assert.AreEqual(insert ? "\u0001sudo \u0005" : "", Sent(scenario));
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    public async Task SudoAndRetryDefaultsSurviveReopeningSonnetDb()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "file-run-tests", Guid.NewGuid().ToString("N"));
        Guid id = Guid.NewGuid();
        try
        {
            using (SonnetDbEngine engine = SonnetDbTestTemplate.Open(root))
            {
                FileRunPreference preference = await FileRunPreference.LoadAsync(new SonnetDbAppDataStore(engine), id);
                preference.Set(true);
                await preference.Pending;
                var service = new SonnetDbSettingsService(engine);
                AppSettings options = await service.GetSettingsAsync();
                Assert.IsTrue(options.TerminalBehavior.RunCommandsWithSudo);
                options.TerminalBehavior.RunCommandsWithSudo = false;
                await service.SaveSettingsAsync(options);
            }
            using (SonnetDbEngine engine = SonnetDbTestTemplate.Open(root))
            {
                FileRunPreference preference = await FileRunPreference.LoadAsync(new SonnetDbAppDataStore(engine), id);
                Assert.IsTrue(preference.Enabled);
                var service = new SonnetDbSettingsService(engine);
                AppSettings options = service.GetStartupSnapshot();
                Assert.IsFalse(options.TerminalBehavior.RunCommandsWithSudo);
                Assert.AreEqual(60, options.General.MaxRetries);
                Assert.AreEqual(2, options.General.ReconnectIntervalSeconds);
                Assert.IsTrue(options.General.FixedReconnectIntervalMigrated);
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task SudoWritesCannotOvertakeAnEarlierSave()
    {
        var disk = new UploadMemoryStore();
        Guid id = Guid.NewGuid();
        FileRunPreference pref = await FileRunPreference.LoadAsync(disk, id);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        disk.BeforeWrite = () => gate.Task;
        pref.Set(true);
        disk.BeforeWrite = null;
        pref.Set(false);
        gate.SetResult();
        await pref.Pending;
        FileRunPreference loaded = await FileRunPreference.LoadAsync(disk, id);
        Assert.IsFalse(loaded.Enabled);
    }

    [TestMethod]
    [DataRow("failure")]
    [DataRow("timeout")]
    [DataRow("new-input")]
    [DataRow("disconnect")]
    [DataRow("new-session")]
    [DataRow("detach")]
    [DataRow("deselect")]
    [DataRow("sudo-changed")]
    public Task CdMustSucceedInTheOriginalIdleSession(string reason) => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create(timeout: reason == "timeout" ? 0 : 10000);
        try
        {
            Feed(scenario.Control, "\e]7;file://test.invalid/home/u\a$ ");
            SelectProgram(scenario.Pane);
            await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
            string receipt = Receipt(scenario);
            switch (reason)
            {
                case "failure": Feed(scenario.Control, Receipt(scenario, 1)); break;
                case "timeout": await Task.Delay(150); break;
                case "new-input": scenario.Control.WriteInput("pwd\r"u8.ToArray()); break;
                case "disconnect": scenario.Tab.MarkDisconnected(); break;
                case "new-session": scenario.Tab.SessionId = Guid.NewGuid(); break;
                case "detach": scenario.Pane.Detach(); break;
                case "deselect": scenario.Pane.SelectedFiles.Clear(); break;
                case "sudo-changed": scenario.Pane.RunWithSudo = true; break;
            }
            string before = Sent(scenario);
            Feed(scenario.Control, receipt);
            Assert.AreEqual(before, Sent(scenario));
            Assert.DoesNotContain("./program", Sent(scenario));
            if (reason == "timeout")
                Assert.AreEqual(Strings.Get("Sftp_RunDirectoryUnconfirmed"), scenario.Host.Toasts.Toasts.Single().Message);
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    [TestMethod]
    public Task CdWaitsForANewMarkedPrompt() => Session.RunOnUiAsync(async () =>
    {
        Scenario scenario = Create();
        try
        {
            Feed(scenario.Control, Prompt);
            SelectProgram(scenario.Pane);
            await scenario.Pane.RunSelectedFileCommand.Execute().FirstAsync();
            string cd = Sent(scenario);
            Feed(scenario.Control, "cd\r\n\e]133;C\a" + Receipt(scenario));
            Assert.AreEqual(cd, Sent(scenario));
            Feed(scenario.Control, "\e]133;D;0\a" + Prompt);
            await Task.Delay(160);
            Assert.AreEqual(cd + "'./program'\r", Sent(scenario));
        }
        finally { await scenario.Tab.DisposeAsync(); }
    });

    private static void CaptureToolbar(Window window, string name)
    {
        using WriteableBitmap bitmap = window.CaptureRenderedFrame() ?? throw new AssertFailedException("未取得文件栏 Skia 帧。");
        string? artifacts = Environment.GetEnvironmentVariable("VELASHELL_UI_ARTIFACTS");
        if (!string.IsNullOrEmpty(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            bitmap.Save(Path.Combine(artifacts, name + ".png"), PngBitmapEncoderOptions.Default);
        }
    }

    private static void Click(Window window, Control control)
    {
        Point center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static RemoteFileInfo Entry(string name, bool executable = true) => new()
    {
        Name = name, FullPath = "/srv/app/" + name, IsDirectory = false, IsExecutableFile = executable,
        Size = 1024, Permissions = executable ? "-rwxr-xr-x" : "-rw-r--r--",
        LastModified = DateTime.UnixEpoch, Owner = "u", Group = "g",
    };

    private static void SelectProgram(FileBrowserViewModel pane, string name = "program")
    {
        var row = new RemoteFileInfoViewModel(Entry(name));
        pane.Files.Add(row);
        pane.SelectedFiles.Add(row);
    }

    private static string Receipt(Scenario scenario, int status = 0)
    {
        string token = Sent(scenario).Split("VelaCd=")[1].Split(':')[0];
        return $"\e]633;P;VelaCd={token}:{status}\a";
    }

    private static Scenario Create(List<RemoteFileInfo>? listing = null, Guid? profileId = null,
        UploadMemoryStore? store = null, bool saved = true, int timeout = 10000)
    {
        ISftpService service = Substitute.For<ISftpService>();
        service.GetWorkingDirectoryAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns("/home/u");
        service.ListDirectoryAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(listing ?? new List<RemoteFileInfo>()));
        var control = new VelaTerminalControl { CursorBlink = false };
        TerminalTabViewModel tab = Tab(control);
        ISessionRepository? repository = null;
        if (profileId is { } id)
        {
            tab.Profile!.Id = id;
            repository = Substitute.For<ISessionRepository>();
            repository.GetSessionAsync(id).Returns(saved ? tab.Profile : null);
        }
        var host = new MainWindowViewModel(sftpService: service, sessionRepository: repository, appDataStore: store)
            { FileRunTimeout = TimeSpan.FromMilliseconds(timeout) };
        host.Layout.AddDocument(new TerminalDocument(tab));
        FileBrowserViewModel pane = host.FileBrowser;
        pane.CurrentPath = "/srv/app";
        var sent = new List<byte[]>();
        control.TypedInput += sent.Add;
        return new(host, tab, control, pane, sent);
    }

    private static TerminalTabViewModel Tab(VelaTerminalControl control) => new(control)
    {
        SessionId = Guid.NewGuid(),
        ConnectionStatus = SessionStatus.Connected,
        RemoteShellKind = RemoteShellKind.Bash,
        Profile = new SessionProfile { Id = Guid.NewGuid(), ConnectionType = ConnectionType.SSH, Name = "directory-test", Host = "test.invalid" },
    };

    private static void Feed(VelaTerminalControl control, string text)
    {
        control.Feed(Encoding.UTF8.GetBytes(text));
        Dispatcher.UIThread.RunJobs();
    }

    private static string Sent(Scenario scenario) => string.Concat(scenario.Sent.Select(Encoding.ASCII.GetString));

    private sealed record Scenario(MainWindowViewModel Host, TerminalTabViewModel Tab, VelaTerminalControl Control, FileBrowserViewModel Pane, List<byte[]> Sent);
}
