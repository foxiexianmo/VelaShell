using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Search;
using NSubstitute;
using ReactiveUI.Primitives;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;
using VelaShell.Services;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
[TestCategory("EditorUI")]
public sealed class RemoteFileEditorFullEditTests
{
    private static HeadlessUnitTestSession _session = null!;
    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static void Init(TestContext _) =>
        _session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RemoteFileEditorFullEditTests).Assembly);

    private const string PathOnServer = "/logs/current.log";
    private static RemoteFileInfo Info(long size, int version = 1) => new()
    {
        Name = "current.log", FullPath = PathOnServer, Size = size,
        LastModified = version == 0 ? default : DateTime.UnixEpoch.AddSeconds(version),
        Permissions = "-rw-r--r--", Owner = "user", Group = "user", IsDirectory = false
    };

    private static async Task UntilAsync(Func<bool> complete)
    {
        var timer = Stopwatch.StartNew();
        while (!complete() && timer.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10);
        Assert.IsTrue(complete(), "等待编辑器状态切换超时。");
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task OpenLargeFile_EditAndUploadWholeDocumentWithOriginalEncoding(bool utf16) => _session.RunOnUiAsync(async () =>
    {
        Guid id = Guid.NewGuid();
        var service = Substitute.For<ISftpService>();
        Encoding encoding = utf16 ? Encoding.BigEndianUnicode : new UTF8Encoding(true);
        string text = "文件开头\r\n" + string.Concat(Enumerable.Repeat(new string('x', 126) + "\r\n", 42000)) + "文件末尾";
        byte[] remote = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
        Assert.IsGreaterThan(RemoteFileTail.MaxBytes, remote.Length);
        int version = 1;
        int uploads = 0;
        string? local = null;
        service.GetFileInfoAsync(id, PathOnServer, Arg.Any<CancellationToken>()).Returns(_ => Info(remote.Length, version));
        service.ReadTailAsync(id, PathOnServer, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => new RemoteFileTail(remote.Length, remote[..512], remote[^call.Arg<int>()..]));
        service.OpenReadAsync(id, PathOnServer, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<Stream>(new MemoryStream(remote)));
        service.UploadFileAsync(id, Arg.Any<string>(), PathOnServer, Arg.Any<IProgress<TransferProgress>?>())
            .Returns(call =>
            {
                local = call.ArgAt<string>(1);
                remote = File.ReadAllBytes(local);
                uploads++;
                version++;
                return Task.CompletedTask;
            });
        var model = new FileBrowserViewModel(service, id);
        BuiltInEditorRequest? opened = null;
        model.OpenInBuiltInEditor = request => { opened = request; return Task.CompletedTask; };
        await model.OpenItemCommand.Execute(new RemoteFileInfoViewModel(Info(remote.Length))).FirstAsync();
        Assert.IsNotNull(opened);
        Assert.IsNull(opened.LocalPath);
        Assert.IsNull(opened.Upload);
        Assert.IsNotNull(opened.FullSource);
        var window = new RemoteFileEditorView(opened.File.Name, PathOnServer, null, null, Encoding.UTF8,
            sourceLifetime: opened.SourceLifetime, readTail: opened.ReadTail)
            { FullSource = opened.FullSource, Zoom = new EditorZoom(null) };
        try
        {
            window.Show();
            var edit = window.FindControl<Button>("FullEditButton")!;
            var editor = window.FindControl<TextEditor>("Editor")!;
            var auto = window.FindControl<CheckBox>("AutoRefreshCheckBox")!;
            await UntilAsync(() => edit.IsEnabled && editor.Document.TextLength > 0);
            Assert.IsTrue(editor.IsReadOnly);
            Assert.IsLessThan(text.Length, editor.Document.TextLength);
            auto.IsChecked = true;
            await UntilAsync(() => edit.IsEnabled);
            editor.Select(editor.Document.TextLength - 4, 4);
            var timer = Stopwatch.StartNew();
            Click(edit);
            await UntilAsync(() => !editor.IsReadOnly || (edit.IsEnabled && edit.Content?.ToString() == Strings.Get("Editor_FullEdit")));
            Assert.IsFalse(editor.IsReadOnly, window.FindControl<TextBlock>("StatusText")!.Text);
            TestContext.WriteLine($"Full edit {remote.Length} bytes in {timer.ElapsedMilliseconds} ms");
            Assert.IsFalse(auto.IsChecked);
            Assert.IsFalse(window.FindControl<Border>("PreviewBar")!.IsVisible);
            Assert.IsTrue(window.FindControl<Button>("SaveButton")!.IsVisible);
            Assert.AreEqual("文件末尾", editor.SelectedText);
            Assert.AreEqual(text, editor.Text);
            editor.Focus();
            window.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.None, null);
            window.KeyRelease(Key.H, RawInputModifiers.Control, PhysicalKey.None, null);
            var search = editor.GetVisualDescendants().OfType<SearchPanel>().Single();
            Assert.IsTrue(search.IsReplaceMode);
            search.Close();
            Assert.IsFalse(window.IsDirtyForTest);
            Assert.IsFalse(editor.CanUndo);
            await window.SaveForTestAsync();
            Assert.AreEqual(0, uploads);
            editor.Document.Replace(0, 4, "更新开头");
            editor.Select(0, 4);
            window.UpdateLayout();
            var point = editor.TranslatePoint(new Point(110, 55), window)!.Value;
            double size = editor.FontSize;
            window.MouseWheel(point, new Vector(0, 1), RawInputModifiers.Control);
            window.UpdateLayout();
            Assert.AreEqual(size * 1.1, editor.FontSize, 0.01);
            var numbers = editor.TextArea.LeftMargins.OfType<AvaloniaEdit.Editing.LineNumberMargin>().Single();
            Assert.AreEqual(editor.FontSize, numbers.GetValue(TextBlock.FontSizeProperty), 0.01);
            Assert.AreEqual("更新开头", editor.SelectedText);
            Assert.IsTrue(editor.CanUndo);
            Assert.IsTrue(window.IsDirtyForTest);
            Assert.AreEqual(0, uploads);
            window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.None, null);
            window.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.None, null);
            await UntilAsync(() => uploads == 1 && !window.IsDirtyForTest);
            byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes("更新开头" + text[4..])];
            Assert.IsTrue(expected.AsSpan().SequenceEqual(remote));
            editor.Document.Insert(editor.Document.TextLength, "完成");
            await window.SaveForTestAsync();
            Assert.AreEqual(2, uploads);
            Assert.IsFalse(window.IsDirtyForTest);
            Assert.IsTrue(remote.AsSpan().EndsWith(encoding.GetBytes("文件末尾完成")));
        }
        finally
        {
            window.Close();
            model.Detach();
        }
        Assert.IsNotNull(local);
        await UntilAsync(() => !Directory.Exists(Path.GetDirectoryName(local)));
    });

    [TestMethod]
    [DataRow("modified")]
    [DataRow("unknownTime")]
    [DataRow("statFailedAfterUpload")]
    [DataRow("appendedAfterUpload")]
    public Task SmallFileGrows_FullEditConfirmsOverwriteAndReleasesOldCopy(string mode) => _session.RunOnUiAsync(async () =>
    {
        string oldDirectory = BuiltInEditTempFiles.NewDirectory();
        string oldCopy = Path.Combine(oldDirectory, "current.log");
        Guid id = Guid.NewGuid();
        var service = Substitute.For<ISftpService>();
        byte[] remote = "first\nlast"u8.ToArray();
        int version = mode == "unknownTime" ? 0 : 1;
        int uploads = 0;
        bool failStat = false;
        service.GetFileInfoAsync(id, PathOnServer, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (failStat)
            {
                failStat = false;
                throw new IOException("stat failed");
            }
            return Info(remote.Length, version);
        });
        service.OpenReadAsync(id, PathOnServer, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<Stream>(new MemoryStream(remote)));
        var source = new RemoteEditorSource(service, id, PathOnServer, local =>
        {
            remote = File.ReadAllBytes(local);
            version++;
            if (++uploads == 1)
            {
                failStat = mode == "statFailedAfterUpload";
                if (mode == "appendedAfterUpload") remote = [.. remote, .. "more"u8];
            }
            return Task.CompletedTask;
        }, CancellationToken.None);
        RemoteFileEditorView window = null!;
        await BuiltInEditTempFiles.OpenOwnedAsync(oldDirectory, () =>
        {
            File.WriteAllText(oldCopy, "old");
            window = new RemoteFileEditorView("current.log", PathOnServer, oldCopy,
                () => throw new InvalidOperationException(), downloadAsync: (_, _) => throw new EditorSizeLimitException(),
                readTail: (_, _) => Task.FromResult(new RemoteFileTail(6L << 20, [], "cut\nlast"u8.ToArray())))
                { FullSource = source };
            window.Show();
            return Task.CompletedTask;
        });
        try
        {
            var editor = window.FindControl<TextEditor>("Editor")!;
            var edit = window.FindControl<Button>("FullEditButton")!;
            await UntilAsync(() => !editor.IsReadOnly);
            window.FindControl<CheckBox>("AutoRefreshCheckBox")!.IsChecked = true;
            await UntilAsync(() => editor.IsReadOnly && edit.IsVisible && edit.IsEnabled);
            Assert.IsTrue(File.Exists(oldCopy));
            Click(edit);
            await UntilAsync(() => !editor.IsReadOnly);
            Assert.IsFalse(Directory.Exists(oldDirectory));
            Assert.AreEqual("first\nlast", editor.Text);
            if (mode is "statFailedAfterUpload" or "appendedAfterUpload")
            {
                editor.Text = "saved";
                await window.SaveForTestAsync();
                Assert.IsFalse(window.IsDirtyForTest);
                Assert.AreEqual(1, uploads);
            }
            if (mode == "modified") version++;

            editor.Text = "my changes";
            int initialUploads = uploads;
            byte[] before = remote;
            foreach (bool confirm in new[] { false, true })
            {
                Task save = window.SaveForTestAsync();
                await UntilAsync(() => window.OwnedWindows.OfType<MessageDialog>().Any());
                var dialog = window.OwnedWindows.OfType<MessageDialog>().Single();
                Assert.AreEqual(initialUploads, uploads);
                Click(dialog.FindControl<Button>(confirm ? "ConfirmButton" : "CancelButton")!);
                await save;
                Assert.AreEqual(!confirm, window.IsDirtyForTest);
                Assert.AreEqual("my changes", editor.Text);
                if (!confirm) Assert.AreSame(before, remote);
            }
            Assert.AreEqual(initialUploads + 1, uploads);
            Assert.AreEqual("my changes", Encoding.UTF8.GetString(remote));
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    [DataRow("short")]
    [DataRow("growth")]
    [DataRow("changed")]
    [DataRow("binary")]
    [DataRow("encoding")]
    [DataRow("cancel")]
    [DataRow("closed")]
    [DataRow("detached")]
    [DataRow("oversize")]
    public Task FailedOrCancelledFullLoadNeverEnablesSave(string mode) => _session.RunOnUiAsync(async () =>
    {
        Guid id = Guid.NewGuid();
        var service = Substitute.For<ISftpService>();
        byte[] input = mode switch
        {
            "binary" => [0, 1, 2, 3],
            "encoding" => [65, 66, 67, 0xee],
            "short" => [65],
            "growth" => "longer"u8.ToArray(),
            _ => "text"u8.ToArray()
        };
        int calls = 0;
        int uploads = 0;
        var gate = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken current = default;
        service.GetFileInfoAsync(id, PathOnServer, Arg.Any<CancellationToken>())
            .Returns(_ => Info(mode == "oversize" ? 9L << 30 : 4, mode == "changed" ? ++calls : 1));
        service.OpenReadAsync(id, PathOnServer, Arg.Any<CancellationToken>())
            .Returns(c => { current = c.Arg<CancellationToken>(); return gate.Task; });
        using var lifetime = new CancellationTokenSource();
        var source = new RemoteEditorSource(service, id, PathOnServer,
            _ => { uploads++; return Task.CompletedTask; }, lifetime.Token);
        int previews = 0;
        var view = new RemoteFileEditorView("current.log", PathOnServer, null, null, sourceLifetime: lifetime.Token, readTail: (_, _) =>
        {
            previews++;
            return Task.FromResult(new RemoteFileTail(6, [], "before"u8.ToArray()));
        }) { FullSource = source };
        try
        {
            view.Show();
            var edit = view.FindControl<Button>("FullEditButton")!;
            var editor = view.FindControl<TextEditor>("Editor")!;
            await UntilAsync(() => edit.IsEnabled && editor.Text == "before");
            var auto = view.FindControl<CheckBox>("AutoRefreshCheckBox")!;
            if (mode == "cancel")
            {
                auto.IsChecked = true;
                await UntilAsync(() => previews >= 2 && edit.IsEnabled);
            }
            Click(edit);
            if (mode == "oversize")
            {
                await service.DidNotReceive().OpenReadAsync(id, PathOnServer, Arg.Any<CancellationToken>());
            }
            else
            {
                await UntilAsync(() => current.CanBeCanceled);
                Assert.IsTrue(editor.IsReadOnly);
                Assert.IsFalse(view.FindControl<Button>("PreviewRefreshButton")!.IsEnabled);
                if (mode == "cancel") Click(edit);
                if (mode == "closed") view.Close();
                if (mode == "detached") lifetime.Cancel();
                if (mode is "cancel" or "closed" or "detached") Assert.IsTrue(current.IsCancellationRequested);
            }
            using var stream = new MemoryStream(input);
            gate.SetResult(stream);
            if (mode is "closed" or "detached") await UntilAsync(() => !stream.CanRead);
            else await UntilAsync(() => edit.IsEnabled && edit.Content?.ToString() == Strings.Get("Editor_FullEdit"));
            Assert.IsTrue(editor.IsReadOnly);
            Assert.AreEqual("before", editor.Text);
            if (mode == "cancel")
            {
                Assert.IsTrue(auto.IsChecked);
                Assert.IsTrue(auto.IsEnabled);
                int prior = previews;
                await view.RefreshForTestAsync();
                Assert.IsGreaterThan(prior, previews);
            }
            else if (mode == "detached")
            {
                await UntilAsync(() => !edit.IsEnabled && edit.Content?.ToString() == Strings.Get("Editor_FullEdit"));
                Assert.IsFalse(auto.IsEnabled);
            }
            else if (mode != "closed")
            {
                var error = view.FindControl<TextBlock>("FullEditError")!;
                Assert.IsTrue(error.IsVisible);
                Assert.AreEqual(Strings.Get(mode switch
                {
                    "binary" => "Editor_PreviewBinary",
                    "encoding" => "Editor_FullEncoding",
                    "oversize" => "Editor_FullMemory",
                    _ => "Editor_ChangedDuringLoad"
                }), error.Text);
            }
            await view.SaveForTestAsync();
            Assert.AreEqual(0, uploads);
            Assert.IsFalse(view.IsDirtyForTest);
        }
        finally
        {
            if (view.IsVisible) view.Close();
        }
    });
}
