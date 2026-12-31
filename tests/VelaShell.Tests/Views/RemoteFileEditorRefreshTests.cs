using System.Diagnostics;
using System.Globalization;
using System.Resources;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Search;
using NSubstitute;
using VelaShell.Core.Localization;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;
using VelaShell.Localization;
using VelaShell.Services;
using VelaShell.Tests.TestSupport;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
[TestCategory("EditorUI")]
public sealed class RemoteFileEditorRefreshTests
{
    public TestContext TestContext { get; set; } = null!;
    private static HeadlessUnitTestSession _session = null!;

    [ClassInitialize]
    public static void Init(TestContext _) =>
        _session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RemoteFileEditorRefreshTests).Assembly);

    [TestMethod]
    public Task CtrlWheel_ZoomsAllWindowsAndPersistsWithoutEditing() => _session.RunOnUiAsync(async () =>
    {
        var store = new UploadMemoryStore();
        var zoom = new EditorZoom(store);
        await using var first = await Fixture.OpenAsync(string.Join('\n', Enumerable.Range(1, 600)), zoom: zoom);
        await using var second = await Fixture.OpenAsync("another view", zoom: zoom);
        await SettleAsync();
        first.Editor.Select(2, 6);
        string selected = first.Editor.SelectedText;
        double baseline = first.Editor.FontSize;
        double title = first.View.FindControl<TextBlock>("TitleText")!.FontSize;
        var point = first.Editor.TranslatePoint(new Point(90, 80), first.View)!.Value;
        first.View.MouseWheel(point, new Vector(0, 1), RawInputModifiers.Control);
        await SettleAsync();
        Assert.AreEqual(110, zoom.Percent);
        Assert.AreEqual(baseline * 1.1, first.Editor.FontSize, 0.01);
        Assert.AreEqual(first.Editor.FontSize, second.Editor.FontSize);
        Assert.AreEqual(title, first.View.FindControl<TextBlock>("TitleText")!.FontSize);
        Assert.AreEqual(selected, first.Editor.SelectedText);
        Assert.IsFalse(first.View.IsDirtyForTest);
        first.View.MouseWheel(point, new Vector(0, -1));
        await SettleAsync();
        Assert.AreEqual(110, zoom.Percent);
        Assert.IsTrue(first.Scroll.Offset.Y > 0);
        first.View.MouseWheel(point, new Vector(0, -1), RawInputModifiers.Control);
        Assert.AreEqual(100, zoom.Percent);
        zoom.Adjust(100);
        Assert.AreEqual(500, zoom.Percent);
        zoom.Adjust(-100);
        Assert.AreEqual(10, zoom.Percent);
        zoom.Adjust(12);
        await zoom.DisposeAsync();
        var restored = new EditorZoom(store);
        await using var third = await Fixture.OpenAsync("reopened", zoom: restored);
        await SettleAsync();
        Assert.AreEqual(130, restored.Percent);
        Assert.AreEqual(baseline * 1.3, third.Editor.FontSize, 0.01);
    });

    [TestMethod]
    [DataRow("en", 1.0, false)]
    [DataRow("zh-Hans", 1.5, true)]
    [DataRow("zh-Hant", 1.25, false)]
    [DataRow("ja", 2.0, true)]
    [DataRow("ko", 1.5, false)]
    public Task Preview_TailOnlyReadOnlyAndToggleRange(string culture, double scale, bool light) => _session.RunOnUiAsync(async () =>
    {
        var limits = new List<int>();
        int uploads = 0;
        string lines = string.Join('\n', Enumerable.Range(1, 1200).Select(n => $"{n:D5}  15:20:05 INFO  Starting worker {n}"));
        var original = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        LocalizedStrings.Instance.Attach(new LocalizationService());
        var view = new RemoteFileEditorView("server.log", "/var/log/server.log", null,
            () => { uploads++; return Task.CompletedTask; }, readTail: (limit, _) =>
            {
                limits.Add(limit);
                byte[] bytes = Encoding.UTF8.GetBytes("partial\n" + lines + $"\nlatest {limits.Count}");
                return Task.FromResult(new RemoteFileTail(9L << 30, "INFO"u8.ToArray(), bytes));
            })
        {
            FullSource = new RemoteEditorSource(Substitute.For<ISftpService>(), Guid.NewGuid(), "/var/log/server.log",
                _ => Task.CompletedTask, CancellationToken.None)
        };
        try
        {
            view.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
            view.Width = view.MinWidth;
            view.Height = view.MinHeight;
            view.Show();
            view.SetRenderScaling(scale);
            var editor = view.FindControl<TextEditor>("Editor")!;
            var size = view.FindControl<Button>("PreviewSizeButton")!;
            var refresh = view.FindControl<Button>("PreviewRefreshButton")!;
            var auto = view.FindControl<CheckBox>("AutoRefreshCheckBox")!;
            var range = view.FindControl<TextBlock>("PreviewRange")!;
            await UntilAsync(() => size.IsEnabled && editor.Text.EndsWith("latest 1", StringComparison.Ordinal));
            await SettleAsync();
            var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.IsTrue(scroll.Offset.Y > 0);
            Assert.AreEqual(editor.Document.TextLength, editor.CaretOffset);
            Assert.IsTrue(editor.IsReadOnly);
            Assert.IsNull(editor.SyntaxHighlighting);
            double originalSize = editor.FontSize;
            var zoomPoint = editor.TranslatePoint(new Point(128, 48), view)!.Value;
            view.MouseWheel(zoomPoint, new Vector(0, 1), RawInputModifiers.Control);
            await SettleAsync();
            Assert.AreEqual(originalSize * 1.1, editor.FontSize, 0.01);
            view.MouseWheel(zoomPoint, new Vector(0, -1), RawInputModifiers.Control);
            Assert.AreEqual(originalSize, editor.FontSize, 0.01);
            Assert.IsFalse(view.FindControl<Button>("SaveButton")!.IsVisible);
            Assert.IsTrue(range.Text!.Contains("9 GiB", StringComparison.Ordinal));
            editor.Focus();
            editor.Select(0, 5);
            Assert.AreEqual("00001", editor.SelectedText);
            view.KeyTextInput("overwrite");
            view.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.None, null);
            view.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.None, null);
            await view.SaveForTestAsync();
            Assert.AreEqual(0, uploads);
            Assert.IsTrue(editor.Text.StartsWith("00001", StringComparison.Ordinal));
            Assert.IsFalse(view.IsDirtyForTest);
            view.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.None, null);
            view.KeyRelease(Key.H, RawInputModifiers.Control, PhysicalKey.None, null);
            Assert.IsFalse(editor.GetVisualDescendants().OfType<SearchPanel>().Any(p => p.IsReplaceMode));
            foreach (var panel in editor.GetVisualDescendants().OfType<SearchPanel>().ToList()) panel.Close();
            view.FindControl<NumericUpDown>("RefreshIntervalInput")!.Value = 60000;
            auto.IsChecked = true;
            await UntilAsync(() => size.IsEnabled && editor.Text.EndsWith("latest 2", StringComparison.Ordinal));
            size.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => !auto.IsEnabled && size.IsEnabled);
            Assert.IsTrue(auto.IsChecked);
            Assert.IsTrue(range.Text.Contains(Strings.Get("Editor_PreviewPaused"), StringComparison.Ordinal));
            await SettleAsync();
            foreach (Control control in new Control[] { range, size, refresh, view.FindControl<Button>("FullEditButton")! })
            {
                var origin = control.TranslatePoint(default, view)!.Value;
                Assert.IsTrue(control.Bounds.Width > 0 && origin.X >= 0 && origin.X + control.Bounds.Width <= view.Bounds.Width + 1);
            }
            string? artifacts = Environment.GetEnvironmentVariable("VELASHELL_UI_ARTIFACTS");
            if (artifacts is not null)
            {
                using var bitmap = view.CaptureRenderedFrame() ?? throw new AssertFailedException();
                bitmap.Save(Path.Combine(artifacts, $"tail-{culture}.png"), PngBitmapEncoderOptions.Default);
            }
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => size.IsEnabled && editor.Text.EndsWith("latest 4", StringComparison.Ordinal));
            size.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => auto.IsEnabled && size.IsEnabled);
            Assert.IsTrue(auto.IsChecked);
            CollectionAssert.AreEqual(new[] { 524288, 524288, 5242880, 5242880, 524288 }, limits);
        }
        finally
        {
            view.Close();
            CultureInfo.CurrentUICulture = original;
            LocalizedStrings.Instance.Attach(new LocalizationService());
        }
    });

    [TestMethod]
    public Task Preview_UnsupportedBackendCanRetryWithoutEnablingSave() => _session.RunOnUiAsync(async () =>
    {
        int calls = 0;
        var view = new RemoteFileEditorView("log", "/log", null, null, readTail: (_, _) =>
            ++calls == 1 ? throw new NotSupportedException() : Task.FromResult(new RemoteFileTail(0, [], [])));
        try
        {
            view.Show();
            var range = view.FindControl<TextBlock>("PreviewRange")!;
            var retry = view.FindControl<Button>("PreviewRefreshButton")!;
            await UntilAsync(() => retry.IsEnabled && range.Text == Strings.Get("Editor_PreviewUnsupported"));
            Assert.IsTrue(view.FindControl<TextEditor>("Editor")!.IsReadOnly);
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => view.FindControl<CheckBox>("AutoRefreshCheckBox")!.IsEnabled);
            Assert.IsTrue(view.FindControl<TextEditor>("Editor")!.IsReadOnly);
            Assert.IsFalse(view.FindControl<Button>("SaveButton")!.IsEnabled);
            Assert.AreEqual(2, calls);
        }
        finally
        {
            view.Close();
        }
    });

    [TestMethod]
    public Task Preview_FullWindowsRotateFailAndCancelWithoutChangingTheSnapshot() => _session.RunOnUiAsync(async () =>
    {
        int count = 0;
        using var source = new CancellationTokenSource();
        var late = new TaskCompletionSource<RemoteFileTail>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken last = default;
        Task<RemoteFileTail> Read(int limit, CancellationToken token)
        {
            last = token;
            count++;
            if (count == 3) throw new EndOfStreamException();
            if (count == 4) return Task.FromResult(new RemoteFileTail(3, [], "new"u8.ToArray()));
            if (count == 5) throw new IOException("unavailable");
            if (count == 6) return late.Task;
            byte[] data = new byte[limit];
            Array.Fill(data, (byte)'x');
            for (int i = 0; i < data.Length - 1; i += 100) data[i] = 10;
            data[^1] = (byte)'!';
            return Task.FromResult(new RemoteFileTail(100L << 20, [65], data));
        }
        var view = new RemoteFileEditorView("test.log", "/test.log", null, null, sourceLifetime: source.Token, readTail: Read);
        try
        {
            var size = view.FindControl<Button>("PreviewSizeButton")!;
            var refresh = view.FindControl<Button>("PreviewRefreshButton")!;
            var editor = view.FindControl<TextEditor>("Editor")!;
            long before = GC.GetTotalAllocatedBytes();
            var timer = Stopwatch.StartNew();
            view.Show();
            await UntilAsync(() => size.IsEnabled && editor.Document.TextLength == RemoteEditorPreview.DefaultBytes - 1);
            await SettleAsync();
            TestContext.WriteLine($"512 KiB to layout {timer.ElapsedMilliseconds} ms, process allocation delta {GC.GetTotalAllocatedBytes() - before:N0}");
            before = GC.GetTotalAllocatedBytes();
            timer.Restart();
            size.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => size.IsEnabled && editor.Document.TextLength == RemoteFileTail.MaxBytes - 1);
            await SettleAsync();
            TestContext.WriteLine($"5 MiB to layout {timer.ElapsedMilliseconds} ms, process allocation delta {GC.GetTotalAllocatedBytes() - before:N0}");
            Assert.AreEqual('!', editor.Text[^1]);
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => editor.Text == "new");
            Assert.IsTrue(editor.IsReadOnly);
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => view.FindControl<TextBlock>("StatusText")!.Text!.Contains("unavailable", StringComparison.Ordinal));
            Assert.AreEqual("new", editor.Text);
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(refresh.IsEnabled);
            source.Cancel();
            Assert.IsTrue(last.IsCancellationRequested);
            late.SetResult(new RemoteFileTail(4, [], "late"u8.ToArray()));
            await SettleAsync();
            Assert.AreEqual("new", editor.Text);
            Assert.IsFalse(refresh.IsEnabled);
            Assert.AreEqual(6, count);
        }
        finally
        {
            view.Close();
        }
    });

    [TestMethod]
    [DataRow("clean")]
    [DataRow("dirty")]
    [DataRow("during")]
    public Task Preview_GrowingFileProtectsEditsEvenDuringTailRead(string state) => _session.RunOnUiAsync(async () =>
    {
        var gate = new TaskCompletionSource<RemoteFileTail>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        await using var f = await Fixture.OpenAsync("before", readTail: (_, _) => { requests++; return gate.Task; });
        if (state == "dirty") f.Editor.Text = "mine";
        f.Auto.IsChecked = true;
        Task refresh = f.View.RefreshForTestAsync();
        f.Remote.Fail(new EditorSizeLimitException(), false);
        if (state != "dirty") await UntilAsync(() => requests == 1);
        if (state == "during") f.Editor.Text = "mine";
        gate.SetResult(new RemoteFileTail(1L << 30, [65], "cut\nlatest"u8.ToArray()));
        await refresh;
        Assert.AreEqual(state == "dirty" ? 0 : 1, requests);
        Assert.AreEqual(state == "clean" ? "latest" : "mine", f.Editor.Text);
        Assert.AreEqual(state == "clean", f.Editor.IsReadOnly);
        Assert.AreEqual(state != "clean", f.View.IsDirtyForTest);
        Assert.AreEqual(state == "clean", f.Auto.IsChecked == true);
        Assert.AreEqual("before", File.ReadAllText(f.LocalPath));
        if (state == "clean")
        {
            await f.View.SaveForTestAsync();
            Assert.AreEqual(0, f.UploadCount);
        }
    });

    [TestMethod]
    public Task DefaultsAndImmediateRefresh_OverwriteUnsavedEditsAndClearUndo() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        Assert.AreNotEqual(true, f.Auto.IsChecked);
        Assert.AreNotEqual(true, f.Keep.IsChecked);
        Assert.AreEqual(1000m, f.Interval.Value);
        Assert.IsTrue(f.Auto.IsEnabled);
        f.Editor.Text = "unsaved";
        f.Auto.IsChecked = true;
        Assert.AreEqual(1, f.Remote.Count, "启用必须立即读取,不等第一个间隔。");
        Assert.IsFalse(f.Editor.IsReadOnly);
        f.Editor.Text = "typed during download";
        Task refresh = f.View.RefreshForTestAsync();
        f.Remote.Complete("remote");
        await refresh;
        Assert.AreEqual("remote", f.Editor.Text);
        string localContent = await File.ReadAllTextAsync(f.LocalPath);
        Assert.AreEqual("remote", localContent);
        Assert.IsFalse(f.View.IsDirtyForTest);
        Assert.IsFalse(f.Editor.CanUndo);
        Assert.AreEqual(f.Editor.Document.TextLength, f.Editor.CaretOffset);
    });

    [TestMethod]
    public Task SmallEditsUseOneDocumentChange_AndIdenticalContentSkipsChanges() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("prefix:old:suffix");
        var changes = new List<(int Removed, int Added)>();
        f.Editor.Document.Changed += (_, e) => changes.Add((e.RemovalLength, e.InsertionLength));
        object document = f.Editor.Document;
        await f.RefreshAsync("prefix:new:suffix");
        Assert.AreSame(document, f.Editor.Document);
        CollectionAssert.AreEqual(new[] { (3, 3) }, changes);
        await f.RefreshAsync("prefix:new:suffix");
        Assert.HasCount(1, changes);
        await f.RefreshAsync("prefix:new:suffix+tail");
        Assert.AreEqual((0, 5), changes.Last());
        await f.RefreshAsync("");
        Assert.AreEqual("", f.Editor.Text);
        Assert.AreEqual(0, f.Editor.CaretOffset);
    });

    [TestMethod]
    public Task KeepPosition_PreservesBothScrollAxesCaretAndSelection_AndClampsTruncation() => _session.RunOnUiAsync(async () =>
    {
        string content = string.Join('\n', Enumerable.Range(0, 300).Select(i => $"{i}:" + new string('x', 400)));
        await using var f = await Fixture.OpenAsync(content);
        f.Keep.IsChecked = true;
        f.Editor.Select(500, 23);
        f.Editor.CaretOffset = 500; // 反向选区的光标在起点。
        f.Editor.UpdateLayout();
        f.Scroll.Offset = new Vector(120, 800);
        Vector offset = f.Scroll.Offset;
        Assert.IsTrue(offset.X > 0 && offset.Y > 0, "前置:必须实际滚动,避免零偏移假通过。");
        await f.RefreshAsync(content + "\nappended");
        await SettleAsync();
        Assert.AreEqual(offset.X, f.Scroll.Offset.X, 1);
        Assert.AreEqual(offset.Y, f.Scroll.Offset.Y, 1);
        Assert.AreEqual(500, f.Editor.CaretOffset);
        Assert.AreEqual(500, f.Editor.SelectionStart);
        Assert.AreEqual(23, f.Editor.SelectionLength);
        await f.RefreshAsync("short");
        await SettleAsync();
        Assert.AreEqual(5, f.Editor.CaretOffset);
        Assert.AreEqual(0, f.Editor.SelectionLength);
        Assert.AreEqual(0, f.Scroll.Offset.Y, 1);
        Assert.AreEqual(0, f.Scroll.Offset.X, 1);
    });

    [TestMethod]
    public Task FollowEnd_ScrollsToCaret_EvenWhenRemoteContentIsUnchanged() => _session.RunOnUiAsync(async () =>
    {
        string content = string.Join('\n', Enumerable.Range(0, 300).Select(i => "line " + i));
        await using var f = await Fixture.OpenAsync(content);
        await f.RefreshAsync(content + "\nlast line");
        await SettleAsync();
        Assert.AreEqual(f.Editor.Document.TextLength, f.Editor.CaretOffset);
        Assert.IsTrue(f.Scroll.Offset.Y > 0);
        f.Editor.CaretOffset = 0;
        f.Scroll.Offset = default;
        await f.RefreshAsync(content + "\nlast line");
        await SettleAsync();
        Assert.AreEqual(f.Editor.Document.TextLength, f.Editor.CaretOffset);
        Assert.IsTrue(f.Scroll.Offset.Y > 0);
    });

    [TestMethod]
    public Task ToggleOffAndOn_DiscardsLateResponseAndNeverOverlapsDownloads() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        f.Auto.IsChecked = true;
        Task old = f.View.RefreshForTestAsync();
        CancellationToken token = f.Remote.CurrentToken;
        f.Auto.IsChecked = false;
        Assert.IsTrue(token.IsCancellationRequested);
        f.Auto.IsChecked = true;
        Assert.AreEqual(1, f.Remote.Count);
        f.Remote.Complete("obsolete"); // 后端刻意不响应取消。
        await old;
        await UntilAsync(() => f.Remote.Count == 2);
        Assert.AreEqual("initial", f.Editor.Text);
        string localContent = await File.ReadAllTextAsync(f.LocalPath);
        Assert.AreEqual("initial", localContent);
        Task current = f.View.RefreshForTestAsync();
        f.Remote.Complete("latest");
        await current;
        Assert.AreEqual("latest", f.Editor.Text);
        Assert.AreEqual(1, f.Remote.MaxConcurrent);
        Assert.HasCount(1, Directory.GetFiles(f.DirectoryPath));
    });

    [TestMethod]
    public Task IntervalChangesRestartTimer_AndSlowReadsDoNotQueueTicks() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        await f.RefreshAsync("first");
        f.Interval.Value = 100;
        await UntilAsync(() => f.Remote.Count == 2);
        await Task.Delay(230);
        Assert.AreEqual(2, f.Remote.Count);
        Assert.AreEqual(1, f.Remote.MaxConcurrent);
        Task current = f.View.RefreshForTestAsync();
        f.Remote.Complete("second");
        await current;
        f.Auto.IsChecked = false;
        await Task.Delay(150);
        Assert.AreEqual(2, f.Remote.Count);
        f.Interval.Value = 101.9m;
        Assert.AreEqual(101m, f.Interval.Value);
        f.Interval.Value = 1;
        Assert.AreEqual(100m, f.Interval.Value);
    });

    [TestMethod]
    public Task SaveCancelsPendingRefresh_AndRefreshWaitsForUpload() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        f.Auto.IsChecked = true;
        Task obsolete = f.View.RefreshForTestAsync();
        f.Editor.Text = "save me";
        f.UploadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task save = f.View.SaveForTestAsync();
        await UntilAsync(() => f.UploadCount == 1);
        Assert.IsTrue(f.Remote.CurrentToken.IsCancellationRequested);
        f.Remote.Complete("old remote");
        await obsolete;
        await f.View.RefreshForTestAsync();
        Assert.AreEqual(1, f.Remote.Count);
        Assert.AreEqual("save me", f.Editor.Text);
        string localContent = await File.ReadAllTextAsync(f.LocalPath);
        Assert.AreEqual("save me", localContent);
        f.UploadGate.SetResult();
        await save;
        Assert.IsFalse(f.View.IsDirtyForTest);
        await f.RefreshAsync("saved remotely");
        Assert.AreEqual("saved remotely", f.Editor.Text);
    });

    [TestMethod]
    public Task ClosingDuringRepeatedSave_StillWaitsForTheActualUpload() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        f.Editor.Text = "saved";
        f.UploadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task save = f.View.SaveForTestAsync();
        await UntilAsync(() => f.UploadCount == 1);
        Assert.AreSame(save, f.View.SaveForTestAsync());
        f.View.Close();
        Assert.IsTrue(f.View.IsVisible);
        f.UploadGate.SetResult();
        await save;
        await UntilAsync(() => !f.View.IsVisible);
        await UntilAsync(() => !Directory.Exists(f.DirectoryPath));
    });

    [TestMethod]
    public Task CloseKeepsTempDirectoryUntilIgnoringCancellationBackendFinishes() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        f.Auto.IsChecked = true;
        Task read = f.View.RefreshForTestAsync();
        f.View.Close();
        Assert.IsFalse(f.View.IsVisible);
        Assert.IsTrue(Directory.Exists(f.DirectoryPath));
        Assert.IsTrue(f.Remote.CurrentToken.IsCancellationRequested);
        f.Remote.Complete("late");
        await read;
        await UntilAsync(() => !Directory.Exists(f.DirectoryPath));
        Assert.AreEqual("initial", f.Editor.Text);
    });

    [TestMethod]
    public Task CancellingCloseResumesRefresh_AndTheConfirmationDoesNotLoseEdits() => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        await f.RefreshAsync("remote");
        f.Interval.Value = 100;
        f.Editor.Text = "unsaved";
        f.View.Close();
        await UntilAsync(() => f.View.OwnedWindows.OfType<MessageDialog>().Any());
        await Task.Delay(160);
        Assert.AreEqual(1, f.Remote.Count);
        Assert.AreEqual("unsaved", f.Editor.Text);
        f.View.OwnedWindows.OfType<MessageDialog>().Single().Close(false);
        await UntilAsync(() => f.Remote.Count == 2);
        Assert.IsTrue(f.View.IsVisible);
        Task refresh = f.View.RefreshForTestAsync();
        f.Remote.Complete("latest");
        await refresh;
        Assert.AreEqual("latest", f.Editor.Text);
    });

    [TestMethod]
    public Task SourceLifetimeStopsActiveOrIdleRefresh_AndMultipleWindowsStayIndependent() => _session.RunOnUiAsync(async () =>
    {
        await using var first = await Fixture.OpenAsync("one");
        await using var second = await Fixture.OpenAsync("two");
        first.Auto.IsChecked = true;
        Task read = first.View.RefreshForTestAsync();
        await second.RefreshAsync("updated two");
        first.Source.Cancel();
        await UntilAsync(() => !first.Auto.IsEnabled);
        Assert.AreNotEqual(true, first.Auto.IsChecked);
        Assert.IsTrue(first.Remote.CurrentToken.IsCancellationRequested);
        first.Remote.Complete("late one");
        await read;
        Assert.AreEqual("one", first.Editor.Text);
        Assert.IsTrue(second.Auto.IsChecked);
        second.Source.Cancel();
        await UntilAsync(() => !second.Auto.IsEnabled);
        Assert.AreNotEqual(true, second.Auto.IsChecked);
    });

    [TestMethod]
    [DataRow("permission")]
    [DataRow("missing")]
    [DataRow("disconnect")]
    [DataRow("partial")]
    [DataRow("too-large")]
    public Task FailedReadsKeepContentAndLocalCopy_StopAndAllowExplicitRetry(string failure) => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("initial");
        f.Editor.Text = "unsaved";
        f.Auto.IsChecked = true;
        Task refresh = f.View.RefreshForTestAsync();
        if (failure == "too-large")
        {
            f.Remote.Complete(new byte[5 * 1024 * 1024 + 1]);
        }
        else
        {
            Exception error = failure switch
            {
                "permission" => new UnauthorizedAccessException("denied"),
                "missing" => new FileNotFoundException("missing"),
                _ => new IOException("connection reset")
            };
            f.Remote.Fail(error, failure == "partial");
        }
        await refresh;
        Assert.AreNotEqual(true, f.Auto.IsChecked);
        Assert.AreEqual("unsaved", f.Editor.Text);
        Assert.IsTrue(f.View.IsDirtyForTest);
        string localContent = await File.ReadAllTextAsync(f.LocalPath);
        Assert.AreEqual("initial", localContent);
        Assert.HasCount(1, Directory.GetFiles(f.DirectoryPath));
        Assert.IsFalse(string.IsNullOrEmpty(f.View.FindControl<TextBlock>("StatusText")!.Text));
        await f.RefreshAsync("retry succeeded");
        Assert.AreEqual("retry succeeded", f.Editor.Text);
        Assert.IsFalse(f.View.IsDirtyForTest);
    });

    [TestMethod]
    [DataRow("utf8-bom")]
    [DataRow("utf16-le")]
    [DataRow("utf16-be")]
    [DataRow("gbk")]
    public Task RefreshPreservesRemoteEncodingAndBomOnSubsequentSave(string name) => _session.RunOnUiAsync(async () =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = name switch
        {
            "utf8-bom" => new UTF8Encoding(true),
            "utf16-le" => Encoding.Unicode,
            "utf16-be" => Encoding.BigEndianUnicode,
            _ => Encoding.GetEncoding(936)
        };
        await using var f = await Fixture.OpenAsync("initial", Encoding.GetEncoding(936));
        byte[] remote = [.. encoding.GetPreamble(), .. encoding.GetBytes("远端文本")];
        await f.RefreshAsync(remote);
        Assert.AreEqual("远端文本", f.Editor.Text);
        byte[] localContent = await File.ReadAllBytesAsync(f.LocalPath);
        CollectionAssert.AreEqual(remote, localContent);
        f.Auto.IsChecked = false;
        f.Editor.Text += "修改";
        await f.View.SaveForTestAsync();
        byte[] saved = await File.ReadAllBytesAsync(f.LocalPath);
        CollectionAssert.AreEqual(new byte[] { }.Concat(encoding.GetPreamble()).Concat(encoding.GetBytes("远端文本修改")).ToArray(), saved);
    });

    [TestMethod]
    [DataRow("en")]
    [DataRow("zh-Hans")]
    [DataRow("zh-Hant")]
    [DataRow("ja")]
    [DataRow("ko")]
    public Task MinimumWindowKeepsControlsUsable_AndProducesPreview(string cultureName) => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("# configuration\nkey=value\n");
        var resources = new ResourceManager("VelaShell.Core.Resources.Strings", typeof(Strings).Assembly);
        var culture = CultureInfo.GetCultureInfo(cultureName);
        f.Auto.Content = resources.GetString("Editor_AutoRefresh", culture);
        f.Keep.Content = resources.GetString("Editor_KeepViewPosition", culture);
        f.View.Width = f.View.MinWidth;
        f.View.Height = f.View.MinHeight;
        await SettleAsync();
        var caretStatus = f.View.FindControl<TextBlock>("CaretStatusText")!;
        foreach (Control control in new Control[] { f.Auto, f.Interval, f.Keep, caretStatus })
        {
            Assert.IsTrue(control.Bounds.Width > 0 && control.Bounds.Height > 0);
            Point? point = control.TranslatePoint(default, f.View);
            Assert.IsNotNull(point);
            Assert.IsTrue(point.Value.X >= 0 && point.Value.X + control.Bounds.Width <= f.View.Bounds.Width + 1);
            Assert.IsTrue(point.Value.Y + control.Bounds.Height <= f.View.Bounds.Height + 1);
        }
        Point? caretPosition = caretStatus.TranslatePoint(default, f.View);
        Point? refreshPosition = f.Auto.TranslatePoint(default, f.View);
        Assert.IsNotNull(caretPosition);
        Assert.IsNotNull(refreshPosition);
        Assert.IsTrue(caretPosition.Value.X + caretStatus.Bounds.Width <= refreshPosition.Value.X,
            "行列状态不能与自动刷新控件重叠。");
        AssertRefreshLayout(f);
        string? output = Environment.GetEnvironmentVariable("VELASHELL_EDITOR_PREVIEW");
        if (!string.IsNullOrEmpty(output) && cultureName == "zh-Hans")
        {
            using (WriteableBitmap? small = f.View.CaptureRenderedFrame())
            {
                Assert.IsNotNull(small);
                using FileStream smallFile = File.Create(Path.ChangeExtension(output, "min.png"));
                small.Save(smallFile, PngBitmapEncoderOptions.Default);
            }
            f.View.Width = 1160;
            f.View.Height = 820;
            await SettleAsync();
            using WriteableBitmap? frame = f.View.CaptureRenderedFrame();
            Assert.IsNotNull(frame);
            using FileStream file = File.Create(output);
            frame.Save(file, PngBitmapEncoderOptions.Default);
        }
    });

    [TestMethod]
    [DataRow("dark", 1.0)]
    [DataRow("dark", 1.5)]
    [DataRow("dark", 2.0)]
    [DataRow("light", 1.0)]
    [DataRow("light", 1.5)]
    [DataRow("light", 2.0)]
    public Task RefreshControlsFitAndRespondAtDisplayScale(string theme, double scale) => _session.RunOnUiAsync(async () =>
    {
        await using var f = await Fixture.OpenAsync("# configuration\nkey=value\n");
        f.View.RequestedThemeVariant = theme == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        f.View.Width = f.View.MinWidth;
        f.View.Height = f.View.MinHeight;
        f.View.SetRenderScaling(scale);
        await SettleAsync();
        Assert.AreEqual(scale, f.View.RenderScaling);
        AssertRefreshLayout(f);
        foreach (CheckBox box in new[] { f.Auto, f.Keep })
        {
            var frame = box.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CheckFrame");
            Point point = frame.TranslatePoint(new Point(7, 7), f.View)!.Value;
            f.View.MouseDown(point, MouseButton.Left);
            f.View.MouseUp(point, MouseButton.Left);
            Assert.IsTrue(box.IsChecked);
        }
        f.View.MouseMove(new Point(50, 90));
        await SettleAsync();
        AssertRefreshLayout(f);
        using WriteableBitmap bitmap = f.View.CaptureRenderedFrame() ?? throw new AssertFailedException("未取得编辑器渲染帧。");
        string? artifacts = Environment.GetEnvironmentVariable("VELASHELL_UI_ARTIFACTS");
        if (!string.IsNullOrEmpty(artifacts))
        {
            Directory.CreateDirectory(artifacts);
            bitmap.Save(Path.Combine(artifacts, $"editor-{theme}-{scale:0.0}.png"), PngBitmapEncoderOptions.Default);
        }
        f.Auto.IsChecked = false;
    });

    private static void AssertRefreshLayout(Fixture f)
    {
        Rect Bounds(Control c) => new(c.TranslatePoint(default, f.View)!.Value, c.Bounds.Size);
        Rect input = Bounds(f.Interval);
        Rect unit = Bounds(f.View.FindControl<TextBlock>("RefreshIntervalUnit")!);
        Assert.AreEqual(76, input.Width, 0.7);
        Assert.AreEqual(24, input.Height, 0.7);
        Assert.AreEqual(4, unit.Left - input.Right, 0.7);
        Assert.AreEqual(12, input.Left - Bounds(f.Auto).Right, 0.7);
        Assert.AreEqual(12, Bounds(f.Keep).Left - unit.Right, 0.7);
        Assert.AreEqual(input.Center.Y, unit.Center.Y, 1);
        foreach (CheckBox box in new[] { f.Auto, f.Keep })
        {
            Rect frame = Bounds(box.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CheckFrame"));
            Rect label = Bounds(box.GetVisualDescendants().OfType<ContentPresenter>().Single());
            Assert.AreEqual(14, frame.Width, 0.7);
            Assert.AreEqual(14, frame.Height, 0.7);
            Assert.AreEqual(input.Center.Y, frame.Center.Y, 1);
            Assert.AreEqual(frame.Center.Y, label.Center.Y, 1);
            Assert.IsTrue(label.Left > frame.Right && label.Right <= Bounds(box).Right + 0.7);
        }
        Rect textBox = Bounds(f.Interval.GetVisualDescendants().OfType<TextBox>().Single());
        Assert.IsTrue(textBox.Top >= input.Top - 0.7 && textBox.Bottom <= input.Bottom + 0.7,
            $"数字框内部输入区 {textBox} 超出了外框 {input}。");
    }

    private static async Task SettleAsync()
    {
        await Task.Delay(25);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromSeconds(5)) { await Task.Delay(5); }
        Assert.IsTrue(condition(), "等待受控任务超时。");
    }

    private sealed class Downloads
    {
        private readonly Queue<(string Path, TaskCompletionSource<byte[]> Result)> _pending = new();
        private int _concurrent;
        public int Count { get; private set; }
        public int MaxConcurrent { get; private set; }
        public CancellationToken CurrentToken { get; private set; }

        public async Task RunAsync(string path, CancellationToken token)
        {
            Count++;
            CurrentToken = token;
            MaxConcurrent = Math.Max(MaxConcurrent, ++_concurrent);
            var result = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending.Enqueue((path, result));
            try
            {
                byte[] bytes = await result.Task; // 模拟不响应取消的真实后端。
                await File.WriteAllBytesAsync(path, bytes);
            }
            finally { _concurrent--; }
        }

        public void Complete(string text) => Complete(Encoding.UTF8.GetBytes(text));
        public void Complete(byte[] bytes) => _pending.Dequeue().Result.SetResult(bytes);
        public void Fail(Exception error, bool partial)
        {
            var item = _pending.Dequeue();
            if (partial) { File.WriteAllText(item.Path, "partial download"); }
            item.Result.SetException(error);
        }
        public void FinishAll()
        {
            while (_pending.Count != 0) { Complete("cleanup"); }
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "vela-refresh-test-" + Guid.NewGuid().ToString("N"));
        public string LocalPath => Path.Combine(DirectoryPath, "config.conf");
        public RemoteFileEditorView View { get; private set; } = null!;
        public Downloads Remote { get; } = new();
        public CancellationTokenSource Source { get; } = new();
        public TaskCompletionSource? UploadGate { get; set; }
        public int UploadCount { get; private set; }
        public TextEditor Editor => View.FindControl<TextEditor>("Editor")!;
        public CheckBox Auto => View.FindControl<CheckBox>("AutoRefreshCheckBox")!;
        public CheckBox Keep => View.FindControl<CheckBox>("KeepViewPositionCheckBox")!;
        public NumericUpDown Interval => View.FindControl<NumericUpDown>("RefreshIntervalInput")!;
        public ScrollViewer Scroll => Editor.GetVisualDescendants().OfType<ScrollViewer>().First();

        public static async Task<Fixture> OpenAsync(string content, Encoding? encoding = null,
            Func<int, CancellationToken, Task<RemoteFileTail>>? readTail = null, EditorZoom? zoom = null)
        {
            var f = new Fixture();
            Directory.CreateDirectory(f.DirectoryPath);
            await File.WriteAllTextAsync(f.LocalPath, content);
            f.View = new RemoteFileEditorView("config.conf", "/etc/config.conf", f.LocalPath,
                                            () => { f.UploadCount++; return f.UploadGate?.Task ?? Task.CompletedTask; },
                                            encoding, f.Remote.RunAsync, f.Source.Token, readTail) { Zoom = zoom ?? new EditorZoom(null) };
            f.View.Show();
            await UntilAsync(() => !f.Editor.IsReadOnly);
            f.View.UpdateLayout();
            return f;
        }

        public Task RefreshAsync(string text) => RefreshAsync(Encoding.UTF8.GetBytes(text));
        public async Task RefreshAsync(byte[] bytes)
        {
            Auto.IsChecked = true;
            Task read = View.RefreshForTestAsync();
            Remote.Complete(bytes);
            await read;
        }

        public async ValueTask DisposeAsync()
        {
            Auto.IsChecked = false;
            Remote.FinishAll();
            UploadGate?.TrySetResult();
            if (View.IsVisible)
            {
                await View.SaveForTestAsync();
                View.Close();
            }
            await UntilAsync(() => !Directory.Exists(DirectoryPath));
            Source.Dispose();
        }
    }
}
