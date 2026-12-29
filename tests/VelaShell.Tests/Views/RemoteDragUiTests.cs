using Avalonia.Headless;
using Avalonia.Threading;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class RemoteDragUiTests
{
    private static HeadlessUnitTestSession _session = null!;
    [ClassInitialize]
    public static void Init(TestContext _) => _session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RemoteDragUiTests).Assembly);

    [TestMethod]
    public Task BackgroundRead_DoesNotWaitOnUi_AndOnlyShellCompletionMarksTheTransferDone() => _session.RunOnUiAsync(async () =>
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        var sink = new FileTransferViewModel();
        var browser = new FileBrowserViewModel(tree.Service, Guid.NewGuid()) { TransferSink = sink };
        using RemoteDragDownload download = await browser.PrepareDragDownloadAsync([new(tree.Add("/file"))], default);
        Assert.IsFalse(sink.IsPanelVisible, "拖出准备阶段必须保留源标签和指针捕获。");
        download.PermitContents();
        using Stream stream = download.OpenFile(0);
        Assert.AreEqual((int)'a', await Task.Run(stream.ReadByte).WaitAsync(TimeSpan.FromSeconds(5)));
        Dispatcher.UIThread.RunJobs();
        Assert.IsTrue(sink.IsPanelVisible);
        TransferItemViewModel row = sink.Transfers.Single();
        Assert.AreEqual(TransferStatus.InProgress, row.Status);
        Assert.AreEqual(Strings.Get("Sftp_DragAwaitingDelivery"), row.ProgressText);
        browser.CurrentPath = "/another-directory";
        browser.SelectedFiles.Clear();
        stream.Position = 0;
        Assert.AreEqual((int)'a', stream.ReadByte());
        Assert.AreEqual(1, tree.Downloads);
        download.Complete(true);
        Dispatcher.UIThread.RunJobs();
        Assert.AreEqual(TransferStatus.Completed, row.Status);
        Assert.IsFalse(row.CanRetry);
        Assert.IsFalse(row.CanCancel);
        browser.Detach();
    });

    [TestMethod]
    public Task LocalDrop_ReportsNumberedPathAndKeepsBatchActiveUntilLastFile() => _session.RunOnUiAsync(async () =>
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        var sink = new FileTransferViewModel();
        var browser = new FileBrowserViewModel(tree.Service, Guid.NewGuid()) { TransferSink = sink };
        string folder = Directory.CreateDirectory(Path.Combine(tree.Root, "desktop")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.cor"), "old");
        using var download = await browser.PrepareDragDownloadAsync([new(tree.Add("/a.cor")), new(tree.Add("/b"))], default);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tree.Write = async (cache, _) =>
        {
            if (tree.Downloads == 2) { second.SetResult(); await finish.Task; }
            await File.WriteAllTextAsync(cache, "abc");
        };
        Task batch = Task.Run(() => WindowsDropDelivery.DeliverAsync(download, folder,
            (_, _) => Task.FromResult(DropConflictChoice.KeepBoth)));
        try
        {
            await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            Assert.IsTrue(sink.IsBatchActive);
            Assert.AreEqual(1, sink.PendingCount);
            Assert.AreEqual(Path.Combine(folder, "a (1).cor"), sink.Transfers.Single(t => t.RemotePath == "/a.cor").LocalPath);
        }
        finally { finish.SetResult(); }
        await batch;
        Dispatcher.UIThread.RunJobs();
        Assert.IsFalse(sink.IsBatchActive);
        Assert.IsTrue(sink.Transfers.All(t => t.Status == TransferStatus.Completed));
        browser.Detach();
    });

    [TestMethod]
    public Task ClosingSourceAndCancellingFromTransferPanel_StopTheExport() => _session.RunOnUiAsync(async () =>
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        var sink = new FileTransferViewModel();
        var browser = new FileBrowserViewModel(tree.Service, Guid.NewGuid()) { TransferSink = sink };
        using RemoteDragDownload download = await browser.PrepareDragDownloadAsync([new(tree.Add("/file"))], default);
        download.PermitContents();
        using Stream stream = download.OpenFile(0);
        await Task.Run(stream.ReadByte);
        Dispatcher.UIThread.RunJobs();
        TransferItemViewModel row = sink.Transfers.Single();
        Assert.IsNotNull(row.CancelItem);
        row.CancelItem();
        Dispatcher.UIThread.RunJobs();
        Assert.AreEqual(TransferStatus.Cancelled, row.Status);
        Assert.IsTrue(download.IsCompleted);
        browser.Detach();

        var closing = new FileBrowserViewModel(tree.Service, Guid.NewGuid());
        using RemoteDragDownload other = await closing.PrepareDragDownloadAsync([new(tree.Files["/file"])], default);
        closing.Detach();
        Assert.IsTrue(other.IsCompleted);
    });
}
