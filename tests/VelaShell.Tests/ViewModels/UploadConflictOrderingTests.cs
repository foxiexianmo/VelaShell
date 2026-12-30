using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ReactiveUI.Primitives;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Core.Sftp;
using VelaShell.Core.Ssh;
using VelaShell.ViewModels;

namespace VelaShell.Tests.ViewModels;

[TestClass]
[TestCategory("FileBrowser")]
public sealed class UploadConflictOrderingTests
{
    [TestMethod]
    [DataRow("ask", true, "/target/item.bin")]
    [DataRow("overwrite", true, "/target/item.bin")]
    [DataRow("rename", false, "/target/item (1).bin")]
    [DataRow("skip", false, "")]
    public async Task DeniedDrop_RespectsOriginalConflictDecision(string policy, bool overwrite, string expected)
    {
        using var rig = new Rig(20, policy);
        var sink = rig.Browser.TransferSink = new();
        rig.Browser.ConfirmRemoteOverwrite = _ => Task.FromResult(FileConflictResolution.Overwrite);
        rig.UploadError = path => new VelaSftpPermissionDeniedException("open") { OpenOrReadPath = path };
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        if (policy == "skip")
        {
            Assert.IsEmpty(rig.Uploads);
            Assert.IsEmpty(rig.SudoUploads);
            return;
        }
        Assert.AreEqual((expected, overwrite), rig.SudoUploads.Single());
        Assert.AreEqual(TransferStatus.Completed, sink.Transfers.Single().Status);
    }

    [TestMethod]
    [DataRow("other")]
    [DataRow("unknown")]
    [DataRow("local")]
    [DataRow("rejected")]
    [DataRow("cancelled")]
    public async Task DeniedDrop_OnlyElevatesKnownRemoteRequestsAndNeverDeletesRejectedTarget(string mode)
    {
        using var rig = new Rig(20, "overwrite", resume: false);
        var sink = rig.Browser.TransferSink = new();
        rig.Browser.TransferOptions.AutoCleanTempFiles = true;
        rig.UploadError = path => mode switch
        {
            "local" => new UnauthorizedAccessException(),
            "other" => new VelaSftpPermissionDeniedException("other") { OpenOrReadPath = "/elsewhere" },
            "unknown" => new VelaSftpPermissionDeniedException("unknown"),
            _ => new VelaSftpPermissionDeniedException("open") { OpenOrReadPath = path }
        };
        rig.SudoResult = () => mode == "cancelled" ? Task.FromCanceled<bool>(new CancellationToken(true)) : Task.FromResult(false);
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        Assert.HasCount(mode is "rejected" or "cancelled" ? 1 : 0, rig.SudoUploads);
        Assert.AreNotEqual(TransferStatus.Completed, sink.Transfers.Single().Status);
        await rig.Files.DidNotReceiveWithAnyArgs().DeleteAsync(default, "");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DroppedDirectory_WhenMkdirAndStatAreDenied_StillChecksBeforeWriting(bool exists)
    {
        using var rig = new Rig(20, resume: false);
        string localDirectory = Path.GetDirectoryName(rig.LocalPath)!;
        string dir = "/target/" + Path.GetFileName(localDirectory);
        string target = dir + "/item.bin";
        rig.Files.EnsureDirectoryAsync(Arg.Any<Guid>(), dir, Arg.Any<CancellationToken>())
            .ThrowsAsync(new VelaSftpPermissionDeniedException("mkdir") { CreateDirectoryPath = dir });
        rig.Files.TryCreateDeniedUploadDirectoryAsync(Arg.Any<Guid>(), dir, Arg.Any<CancellationToken>()).Returns(true);
        rig.Files.ListDirectoryAsync(Arg.Any<Guid>(), dir, Arg.Any<CancellationToken>())
            .ThrowsAsync(new VelaSftpPermissionDeniedException("list"));
        rig.Files.ExistsAsync(Arg.Any<Guid>(), target, Arg.Any<CancellationToken>())
            .ThrowsAsync(new VelaSftpPermissionDeniedException("stat") { AttributesPath = target });
        rig.Files.TryCheckDeniedUploadTargetAsync(Arg.Any<Guid>(), target, Arg.Any<CancellationToken>()).Returns(exists);
        rig.UploadError = path => new VelaSftpPermissionDeniedException("open") { OpenOrReadPath = path };
        int prompts = 0;
        rig.Browser.ConfirmRemoteOverwrite = _ => { prompts++; return Task.FromResult(FileConflictResolution.Skip); };
        await rig.Browser.UploadLocalPathsAsync([localDirectory]);
        Assert.IsNull(rig.Browser.ErrorMessage);
        Assert.AreEqual(exists ? 1 : 0, prompts);
        if (exists) Assert.IsEmpty(rig.Uploads);
        else Assert.AreEqual((target, false), rig.SudoUploads.Single());
    }

    [TestMethod]
    [DataRow(FileConflictResolution.Overwrite, 2, 2)]
    [DataRow(FileConflictResolution.OverwriteAll, 1, 2)]
    [DataRow(FileConflictResolution.Skip, 2, 0)]
    [DataRow(FileConflictResolution.SkipAll, 1, 0)]
    public async Task BatchAnswers_ApplyBeforeResumingEveryExistingFile(FileConflictResolution answer, int expectedPrompts, int expectedUploads)
    {
        using var rig = new Rig(20);
        string other = rig.AddConflictFile("other.bin");
        int prompts = 0;
        rig.Browser.ConfirmRemoteOverwrite = _ => { prompts++; return Task.FromResult(answer); };
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath, other]);
        Assert.AreEqual(expectedPrompts, prompts);
        Assert.HasCount(expectedUploads, rig.Uploads);
    }

    [TestMethod]
    public async Task PickerSubmission_UsesTheSameConflictConfirmation()
    {
        using var rig = new Rig(20);
        int prompts = 0;
        rig.Browser.PickUploadSelection = _ => Task.FromResult<UploadSelectionResult?>(new([rig.LocalPath], "/target", null));
        rig.Browser.ConfirmRemoteOverwrite = _ => { prompts++; return Task.FromResult(FileConflictResolution.Skip); };
        await rig.Browser.UploadCommand.Execute().FirstAsync();
        Assert.AreEqual(1, prompts);
        Assert.IsEmpty(rig.Uploads);
    }

    [TestMethod]
    public async Task ManualRetry_KeepsTheApprovedTarget_WithoutRepeatingThePrompt()
    {
        using var rig = new Rig(20);
        rig.Browser.TransferSink = new();
        rig.FailNextUpload = true;
        int prompts = 0;
        rig.Browser.ConfirmRemoteOverwrite = _ => { prompts++; return Task.FromResult(FileConflictResolution.Overwrite); };
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        TransferItemViewModel failed = rig.Browser.TransferSink.Transfers.Single();
        Assert.IsTrue(failed.IsFailed);
        rig.RejectResume = true;
        await failed.RetryAsync!();
        Assert.AreEqual(1, prompts);
        Assert.AreSequenceEqual([20L, 20L, 0L], rig.Uploads.Select(item => item.Offset).ToArray());
    }

    [TestMethod]
    public async Task SmallerExistingTarget_WaitsForConfirmationBeforeAnyUpload_AndHonoursSkip()
    {
        using var rig = new Rig(20);
        var answer = new TaskCompletionSource<FileConflictResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
        int prompts = 0;
        rig.Browser.ConfirmRemoteOverwrite = _ => { prompts++; return answer.Task; };
        Task upload = rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        Assert.AreEqual(1, prompts);
        Assert.IsEmpty(rig.Uploads, "即使存在可能续传的半截,确认前也不能写入。");
        answer.SetResult(FileConflictResolution.Skip);
        await upload;
        Assert.IsEmpty(rig.Uploads);
    }

    [TestMethod]
    [DataRow(0, true)]
    [DataRow(20, true)]
    [DataRow(100, true)]
    [DataRow(200, true)]
    [DataRow(0, false)]
    [DataRow(20, false)]
    [DataRow(100, false)]
    [DataRow(200, false)]
    public async Task EveryExistingTarget_IsAskedOnce_ThenMayResume(int targetSize, bool resume)
    {
        using var rig = new Rig(targetSize, resume: resume);
        int prompts = 0;
        rig.Browser.ConfirmRemoteOverwrite = _ =>
        {
            prompts++;
            Assert.IsEmpty(rig.Uploads);
            return Task.FromResult(FileConflictResolution.Overwrite);
        };
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        Assert.AreEqual(1, prompts);
        Assert.HasCount(1, rig.Uploads);
        long expected = resume && targetSize is > 0 and < 100 ? targetSize : 0;
        Assert.AreEqual(expected, rig.Uploads[0].Offset);
    }

    [TestMethod]
    [DataRow("overwrite", "/target/item.bin", 20L)]
    [DataRow("rename", "/target/item (1).bin", 0L)]
    [DataRow("skip", "", 0L)]
    public async Task ExplicitPolicy_IsAppliedBeforeResume(string policy, string expectedPath, long expectedOffset)
    {
        using var rig = new Rig(20, policy);
        rig.Browser.ConfirmRemoteOverwrite = _ => throw new AssertFailedException("显式策略不询问。");
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        if (policy == "skip") Assert.IsEmpty(rig.Uploads);
        else
        {
            Assert.HasCount(1, rig.Uploads);
            Assert.AreEqual((expectedPath, expectedOffset), rig.Uploads[0]);
        }
    }

    [TestMethod]
    public async Task ConfirmedOverwrite_ResumeMismatchRestartsWithoutAskingAgain()
    {
        using var rig = new Rig(20);
        rig.RejectResume = true;
        int prompts = 0;
        rig.Browser.ConfirmRemoteOverwrite = _ => { prompts++; return Task.FromResult(FileConflictResolution.Overwrite); };
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        Assert.AreEqual(1, prompts);
        Assert.AreSequenceEqual([20L, 0L], rig.Uploads.Select(item => item.Offset).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MissingConfirmationUi_AbortsInsteadOfOverwriting(bool callbackThrows)
    {
        using var rig = new Rig(20);
        if (callbackThrows)
        {
            // 没有回调以及回调报告窗口不可用,都必须中止。
            rig.Browser.ConfirmRemoteOverwrite = _ => throw new InvalidOperationException(Strings.Get("Sftp_ConfirmUnavailable"));
        }
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        Assert.IsEmpty(rig.Uploads);
        Assert.AreEqual(Strings.Get("Sftp_ConfirmUnavailable"), rig.Browser.ErrorMessage);
    }

    [TestMethod]
    public async Task ManualCloseDuringFirstWrite_AllowsLaterFilesAndNotificationWithoutReopening()
    {
        using var rig = new Rig(20, "overwrite", resume: false);
        string other = rig.AddConflictFile("next.bin");
        int notices = 0;
        var sink = rig.Browser.TransferSink = new() { NotifyCompletion = () => notices++ };
        rig.Browser.TransferOptions.NotifyOnComplete = true;
        rig.Browser.TransferOptions.MaxConcurrentTransfers = 1;
        int activations = 0;
        sink.ActivationRequested += () => activations++;
        bool visibleAtFirstWrite = false;
        rig.FirstWrite = () =>
        {
            visibleAtFirstWrite = sink.IsPanelVisible;
            sink.IsPanelVisible = false;
        };
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath, other]);
        Assert.IsTrue(visibleAtFirstWrite);
        Assert.HasCount(2, rig.Uploads);
        Assert.HasCount(2, sink.Transfers);
        Assert.AreEqual(1, notices);
        Assert.AreEqual(0, activations);
        Assert.IsFalse(sink.IsPanelVisible);
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        Assert.IsTrue(sink.IsPanelVisible);
        Assert.AreEqual(2, notices);
        Assert.HasCount(3, rig.Uploads);
    }

    [TestMethod]
    public async Task NewUploadBatch_DoesNotInheritOverwriteAllFromPreviousBatch()
    {
        using var rig = new Rig(20);
        int prompts = 0;
        rig.Browser.ConfirmRemoteOverwrite = _ => { prompts++; return Task.FromResult(FileConflictResolution.OverwriteAll); };
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        await rig.Browser.UploadLocalPathsAsync([rig.LocalPath]);
        Assert.AreEqual(2, prompts);
        Assert.HasCount(2, rig.Uploads);
    }

    private sealed class Rig : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "VelaShellUploadConflict-" + Guid.NewGuid().ToString("N"));
        private readonly List<RemoteFileInfo> _targets = [];
        internal FileBrowserViewModel Browser { get; }
        internal string LocalPath { get; }
        internal List<(string Path, long Offset)> Uploads { get; } = [];
        internal ISftpService Files { get; } = Substitute.For<ISftpService>();
        internal Func<string, Exception>? UploadError { get; set; }
        internal List<(string Path, bool Overwrite)> SudoUploads { get; } = [];
        internal Func<Task<bool>> SudoResult { get; set; } = () => Task.FromResult(true);
        internal bool RejectResume { get; set; }
        internal bool FailNextUpload { get; set; }
        internal Action? FirstWrite { get; set; }

        internal Rig(int targetSize, string policy = "ask", bool resume = true)
        {
            Directory.CreateDirectory(_root);
            LocalPath = Path.Combine(_root, "item.bin");
            File.WriteAllBytes(LocalPath, new byte[100]);
            var files = Files;
            files.TryUploadDeniedFileAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(),
                    Arg.Any<IProgress<TransferProgress>?>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    SudoUploads.Add((call.ArgAt<string>(2), call.ArgAt<bool>(3)));
                    return SudoResult();
                });
            var target = new RemoteFileInfo
            {
                Name = "item.bin", FullPath = "/target/item.bin", Size = targetSize, IsDirectory = false,
                Permissions = "", Owner = "", Group = "", LastModified = DateTime.UtcNow
            };
            _targets.Add(target);
            files.ListDirectoryAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromResult(_targets.ToList()));
            files.GetFileInfoAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(target));
            files.UploadFileAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(),
                    Arg.Any<IProgress<TransferProgress>?>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    long offset = call.ArgAt<long>(4);
                    Uploads.Add((call.ArgAt<string>(2), offset));
                    if (Uploads.Count == 1) FirstWrite?.Invoke();
                    if (UploadError != null) return Task.FromException(UploadError(call.ArgAt<string>(2)));
                    if (FailNextUpload)
                    {
                        FailNextUpload = false;
                        return Task.FromException(new UnauthorizedAccessException("upload denied"));
                    }
                    return RejectResume && offset > 0
                        ? Task.FromException(new VelaSftpResumeMismatchException("different prefix")) : Task.CompletedTask;
                });
            Browser = new FileBrowserViewModel(files, Guid.NewGuid())
            {
                CurrentPath = "/target",
                TransferOptions = new() { ConflictPolicy = policy, ResumeEnabled = resume, TransferMaxRetries = 0 }
            };
        }

        public void Dispose()
        {
            Browser.Detach();
            Directory.Delete(_root, recursive: true);
        }

        internal string AddConflictFile(string name)
        {
            string path = Path.Combine(_root, name);
            File.WriteAllBytes(path, new byte[100]);
            _targets.Add(new()
            {
                Name = name, FullPath = "/target/" + name, Size = 20, IsDirectory = false,
                Permissions = "", Owner = "", Group = "", LastModified = DateTime.UtcNow
            });
            return path;
        }
    }
}
