using NSubstitute;
using ReactiveUI.Primitives;
using VelaShell.Core.Models;
using VelaShell.Core.Sftp;
using VelaShell.ViewModels;

namespace VelaShell.Tests.ViewModels;

[TestClass]
public sealed class FilePaneClipboardTests
{
    private readonly FilePaneClipboard _clipboard = new();
    private readonly ISftpService _service = Substitute.For<ISftpService>();
    private readonly Guid _session = Guid.NewGuid();
    private readonly FileBrowserViewModel _remote;

    public FilePaneClipboardTests()
    {
        _remote = new(_service, _session) { CurrentPath = "/target", TransferOptions = new() { ConflictPolicy = "skip" } };
        _service.ListDirectoryAsync(_session, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
    }

    private static RemoteFileInfo Entry(string path, bool directory = false, bool link = false) => new()
    {
        Name = path.Split('/')[^1], FullPath = path, Size = 4, IsDirectory = directory, IsSymbolicLink = link,
        Owner = "user", Group = "user", Permissions = "", LastModified = DateTime.UtcNow
    };

    private void Exists(string path, bool directory = false, bool link = false)
    {
        _service.ExistsAsync(_session, path, Arg.Any<CancellationToken>()).Returns(true);
        _service.GetFileInfoAsync(_session, path, Arg.Any<CancellationToken>()).Returns(Entry(path, directory, link));
    }

    [TestMethod]
    public async Task CopyTo_MergeOnce_OverwritesMatchingFilesWithoutDeletingAnything()
    {
        Exists("/target", true);
        Exists("/target/docs", true);
        Exists("/target/docs/a");
        _service.ListDirectoryAsync(_session, "/src/docs", Arg.Any<CancellationToken>())
            .Returns([Entry("/src/docs/a"), Entry("/src/docs/b")]);
        _remote.PickRemoteDirectory = (_, _) => Task.FromResult<string?>("/target");
        var calls = new List<CopyConflict>();
        _remote.ChooseCopyConflict = conflict => { calls.Add(conflict); return Task.FromResult(CopyChoice.Overwrite); };
        _remote.PromptForText = (_, _) => throw new AssertFailedException("Unexpected rename");
        await _remote.CopyToCommand.Execute(new(Entry("/src/docs", true))).FirstAsync();
        Assert.IsNull(_remote.ErrorMessage);
        Assert.IsNotNull(_remote.SuccessMessage);
        Assert.HasCount(1, calls);
        Assert.AreEqual(new CopyConflict("/target/docs", true, true), calls[0]);
        foreach (string name in new[] { "a", "b" })
            await _service.Received(1).CopyAsync(_session, "/src/docs/" + name, "/target/docs/" + name,
                Arg.Any<IProgress<TransferProgress>?>(), Arg.Any<CancellationToken>());
        await _service.DidNotReceiveWithAnyArgs().DeleteAsync(default, null!);
    }

    [TestMethod]
    public async Task RepeatedPaste_UsesFrozenSelection_ReasksOnEveryConflict_AndRejectsOccupiedName()
    {
        _remote.SelectedFiles.Add(new(Entry("/src/a.txt")));
        _clipboard.Copy(_remote);
        _remote.SelectedFiles.Clear();
        _remote.SelectedFiles.Add(new(Entry("/target/b")));
        Exists("/target/a.txt");
        Exists("/target/a (1).txt");
        _service.ListDirectoryAsync(_session, "/target", Arg.Any<CancellationToken>())
            .Returns([Entry("/target/a.txt"), Entry("/target/a (1).txt")]);
        int choices = 0, prompts = 0;
        _remote.ChooseCopyConflict = _ => Task.FromResult(++choices == 1 ? CopyChoice.Overwrite : CopyChoice.Duplicate);
        _remote.PromptForText = (_, name) =>
        {
            if (++prompts == 1) Assert.AreEqual("a (2).txt", name);
            return Task.FromResult<string?>(prompts == 1 ? "a.txt" : "custom.txt");
        };
        await _clipboard.PasteAsync(_remote);
        Assert.IsNull(_remote.ErrorMessage);
        Assert.AreEqual(0, prompts);
        await _clipboard.PasteAsync(_remote);
        Assert.IsNull(_remote.ErrorMessage);
        Assert.AreEqual(2, prompts);
        foreach (string dest in new[] { "a.txt", "custom.txt" })
            await _service.Received(1).CopyAsync(_session, "/src/a.txt", "/target/" + dest,
                Arg.Any<IProgress<TransferProgress>?>(), Arg.Any<CancellationToken>());
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task LastConflictCancel_NoWritesOrDirectoryMemory(bool directory, bool link)
    {
        _remote.SelectedFiles.Add(new(Entry("/src/a")));
        _remote.SelectedFiles.Add(new(Entry("/src/b")));
        _remote.PickRemoteDirectory = (_, _) => Task.FromResult<string?>("/target");
        Exists("/target/a");
        Exists("/target/b", directory, link);
        int calls = 0;
        _remote.ChooseCopyConflict = c =>
        {
            Assert.AreEqual(++calls == 1, c.CanOverwrite);
            return Task.FromResult(calls == 1 ? CopyChoice.Overwrite : CopyChoice.Cancel);
        };
        bool saved = false;
        _remote.RememberTransferDirectory = (_, _) => { saved = true; return Task.CompletedTask; };
        await _remote.CopyToCommand.Execute(_remote.SelectedFiles[0]).FirstAsync();
        Assert.AreEqual(2, calls);
        Assert.IsFalse(saved);
        Assert.IsNull(_remote.SuccessMessage);
        await _service.DidNotReceiveWithAnyArgs().CopyAsync(default, null!, null!);
        await _service.DidNotReceiveWithAnyArgs().EnsureDirectoryAsync(default, null!);
    }

    [TestMethod]
    public async Task NewConflictWhileWaiting_DoesNotOverwriteOrCleanUpTarget()
    {
        _remote.SelectedFiles.Add(new(Entry("/src/a")));
        _clipboard.Copy(_remote);
        _service.ExistsAsync(_session, "/target/a", Arg.Any<CancellationToken>()).Returns(false, true);
        _service.GetFileInfoAsync(_session, "/target/a", Arg.Any<CancellationToken>()).Returns(Entry("/target/a"));
        await _clipboard.PasteAsync(_remote);
        Assert.IsNotNull(_remote.ErrorMessage);
        Assert.IsNull(_remote.SuccessMessage);
        await _service.DidNotReceiveWithAnyArgs().CopyAsync(default, null!, null!);
        await _service.DidNotReceiveWithAnyArgs().DeleteAsync(default, null!);
    }

    [TestMethod]
    public async Task LocalUploadCancelLastConflict_DoesNotEvenCreateEmptyFolders_ThenUploadsRenamedFile()
    {
        using var root = new TempFolder();
        Directory.CreateDirectory(Path.Combine(root.Path, "empty"));
        string file = Path.Combine(root.Path, "a.txt");
        File.WriteAllText(file, "data");
        using var local = new LocalFilePaneViewModel(new());
        await local.NavigateToAsync(root.Path);
        foreach (var entry in local.Entries.Where(e => !e.IsParentEntry)) local.SelectedEntries.Add(entry);
        _clipboard.Copy(local);
        Exists("/target/a.txt");
        _remote.ChooseCopyConflict = _ => Task.FromResult(CopyChoice.Cancel);
        await _clipboard.PasteAsync(_remote);
        await _service.DidNotReceiveWithAnyArgs().EnsureDirectoryAsync(default, null!);
        await _service.DidNotReceiveWithAnyArgs().UploadFileAsync(default, null!, null!);
        _remote.ChooseCopyConflict = _ => Task.FromResult(CopyChoice.Duplicate);
        _remote.PromptForText = (_, _) => Task.FromResult<string?>("other.txt");
        await _clipboard.PasteAsync(_remote);
        Assert.IsNull(_remote.ErrorMessage);
        await _service.Received(1).EnsureDirectoryAsync(_session, "/target/empty", Arg.Any<CancellationToken>());
        await _service.Received(1).UploadFileAsync(_session, file, "/target/other.txt",
            Arg.Any<IProgress<TransferProgress>?>(), 0, Arg.Any<CancellationToken>());
    }

    [TestMethod]
    public async Task UploadMissingSource_DoesNotCleanExistingDestination()
    {
        using var root = new TempFolder();
        string path = Path.Combine(root.Path, "a");
        File.WriteAllText(path, "data");
        using var local = new LocalFilePaneViewModel(new());
        await local.NavigateToAsync(root.Path);
        local.SelectedEntries.Add(local.Entries.Single(entry => entry.Name == "a"));
        _clipboard.Copy(local);
        File.Delete(path);
        Exists("/target/a");
        _remote.ChooseCopyConflict = _ => Task.FromResult(CopyChoice.Overwrite);
        _remote.TransferOptions = new() { ResumeEnabled = false, AutoCleanTempFiles = true };
        _service.UploadFileAsync(default, null!, null!)
            .ReturnsForAnyArgs(Task.FromException(new FileNotFoundException(path)));
        await _clipboard.PasteAsync(_remote);
        Assert.IsNotNull(_remote.ErrorMessage);
        await _service.DidNotReceiveWithAnyArgs().DeleteAsync(default, null!);
    }

    [TestMethod]
    public async Task DownloadMissingSource_DoesNotCleanExistingDestination()
    {
        using var root = new TempFolder();
        string path = Path.Combine(root.Path, "a");
        File.WriteAllText(path, "original");
        using var local = new LocalFilePaneViewModel(new());
        await local.NavigateToAsync(root.Path);
        local.ChooseCopyConflict = _ => Task.FromResult(CopyChoice.Overwrite);
        _remote.TransferOptions = new() { ResumeEnabled = false, AutoCleanTempFiles = true };
        _remote.SelectedFiles.Add(new(Entry("/src/a")));
        _service.DownloadFileAsync(default, null!, null!)
            .ReturnsForAnyArgs(Task.FromException(new FileNotFoundException("/src/a")));
        _clipboard.Copy(_remote);
        await _clipboard.PasteAsync(local);
        Assert.IsNotNull(local.ErrorMessage);
        Assert.AreEqual("original", File.ReadAllText(path));
    }

    [TestMethod]
    public async Task NestedTypeConflict_BlocksMergeBeforeWritingAnySibling()
    {
        Exists("/target/docs", true);
        Exists("/target/docs/sub", true);
        Exists("/target/docs/sub/item", true);
        _service.ListDirectoryAsync(_session, "/src/docs", Arg.Any<CancellationToken>())
            .Returns([Entry("/src/docs/a"), Entry("/src/docs/sub", true)]);
        _service.ListDirectoryAsync(_session, "/src/docs/sub", Arg.Any<CancellationToken>())
            .Returns([Entry("/src/docs/sub/item")]);
        _remote.SelectedFiles.Add(new(Entry("/src/docs", true)));
        _remote.ChooseCopyConflict = _ => Task.FromResult(CopyChoice.Overwrite);
        _clipboard.Copy(_remote);
        await _clipboard.PasteAsync(_remote);
        Assert.IsNotNull(_remote.ErrorMessage);
        await _service.DidNotReceiveWithAnyArgs().CopyAsync(default, null!, null!);
        await _service.DidNotReceiveWithAnyArgs().EnsureDirectoryAsync(default, null!);
        await _service.DidNotReceiveWithAnyArgs().DeleteAsync(default, null!);
    }

    [TestMethod]
    public async Task FtpCopy_CreatesEmptyDirectoriesAndCopiesNestedFilesIndividually()
    {
        var ftp = new FileBrowserViewModel(_service, _session) { CurrentPath = "/target", CopyDirectoriesByEntry = true };
        ftp.SelectedFiles.Add(new(Entry("/src/docs", true)));
        _service.ListDirectoryAsync(_session, "/src/docs", Arg.Any<CancellationToken>())
            .Returns([Entry("/src/docs/empty", true), Entry("/src/docs/sub", true)]);
        _service.ListDirectoryAsync(_session, "/src/docs/sub", Arg.Any<CancellationToken>())
            .Returns([Entry("/src/docs/sub/file")]);
        _clipboard.Copy(ftp);
        await _clipboard.PasteAsync(ftp);
        Assert.IsNull(ftp.ErrorMessage);
        foreach (string path in new[] { "/target/docs", "/target/docs/empty", "/target/docs/sub" })
            await _service.Received(1).EnsureDirectoryAsync(_session, path, Arg.Any<CancellationToken>());
        await _service.Received(1).CopyAsync(_session, "/src/docs/sub/file", "/target/docs/sub/file",
            Arg.Any<IProgress<TransferProgress>?>(), Arg.Any<CancellationToken>());
    }

    [TestMethod]
    public async Task DownloadAndLocalMerge_PreserveUnrelatedFilesAndDoNotResumeOldContent()
    {
        using var root = new TempFolder();
        var target = Directory.CreateDirectory(Path.Combine(root.Path, "target")).FullName;
        var docs = Directory.CreateDirectory(Path.Combine(target, "docs")).FullName;
        File.WriteAllText(Path.Combine(docs, "extra"), "extra");
        File.WriteAllText(Path.Combine(docs, "a"), "x");
        using var local = new LocalFilePaneViewModel(new());
        await local.NavigateToAsync(target);
        local.ChooseCopyConflict = _ => Task.FromResult(CopyChoice.Overwrite);
        _remote.SelectedFiles.Add(new(Entry("/src/docs", true)));
        _service.ListDirectoryAsync(_session, "/src/docs", Arg.Any<CancellationToken>()).Returns([Entry("/src/docs/a")]);
        _service.DownloadFileAsync(default, null!, null!).ReturnsForAnyArgs(call =>
        {
            File.WriteAllText(call.ArgAt<string>(2), "data");
            return Task.CompletedTask;
        });
        _clipboard.Copy(_remote);
        await _clipboard.PasteAsync(local);
        Assert.IsNull(local.ErrorMessage);
        await _service.Received(1).DownloadFileAsync(_session, "/src/docs/a", Path.Combine(docs, "a"),
            Arg.Any<IProgress<TransferProgress>?>(), 0, Arg.Any<CancellationToken>());
        Assert.AreEqual("data", File.ReadAllText(Path.Combine(docs, "a")));
        var source = Directory.CreateDirectory(Path.Combine(root.Path, "docs")).FullName;
        File.WriteAllText(Path.Combine(source, "a"), "local");
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        await local.NavigateToAsync(root.Path);
        local.SelectedEntries.Add(local.Entries.Single(e => e.Name == "docs"));
        _clipboard.Copy(local);
        await local.NavigateToAsync(target);
        await _clipboard.PasteAsync(local);
        Assert.IsNull(local.ErrorMessage);
        Assert.AreEqual("local", File.ReadAllText(Path.Combine(docs, "a")));
        Assert.AreEqual("extra", File.ReadAllText(Path.Combine(docs, "extra")));
        Assert.IsTrue(Directory.Exists(Path.Combine(docs, "empty")));
    }

    private sealed class TempFolder : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("vela-copy-tests-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
