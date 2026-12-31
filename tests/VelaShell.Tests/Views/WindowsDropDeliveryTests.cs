using NSubstitute;
using VelaShell.Core.Models;
using VelaShell.Core.Sftp;
using VelaShell.Core.Ssh;
using VelaShell.Services;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class WindowsDropDeliveryTests
{
    private static Task<DropConflictChoice> Unexpected(string name, bool _) =>
        throw new AssertFailedException($"Unexpected conflict: {name}");

    [TestMethod]
    [DataRow("InternalMultiCor_0_0.cor", "InternalMultiCor_0_0 (2).cor")]
    [DataRow("资料.tar.gz", "资料.tar (2).gz")]
    [DataRow("LICENSE", "LICENSE (2)")]
    [DataRow(".env", ".env (2)")]
    public async Task DeclineNumbersOnlyLocalFile_RedragAfterDeleteUsesOriginal(string name, string numbered)
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        var source = tree.Add("/remote/" + name);
        var folder = Directory.CreateDirectory(Path.Combine(tree.Root, "target")).FullName;
        var original = Path.Combine(folder, name);
        File.WriteAllText(original, "one");
        File.WriteAllText(Path.Combine(folder, UniqueNames.Candidates(name).First()), "two");
        File.WriteAllText(Path.Combine(folder, numbered.Replace("(2)", "(3)")), "three");
        using var first = tree.Download();
        await first.PrepareAsync([source]);
        await WindowsDropDelivery.DeliverAsync(first, folder, (path, directory) =>
        {
            Assert.IsFalse(directory);
            Assert.AreEqual(original, path);
            return Task.FromResult(DropConflictChoice.KeepBoth);
        });
        Assert.AreEqual("one", File.ReadAllText(original));
        Assert.AreEqual("abc", File.ReadAllText(Path.Combine(folder, numbered)));
        File.Delete(original);
        using var second = tree.Download();
        await second.PrepareAsync([source]);
        await WindowsDropDelivery.DeliverAsync(second, folder, Unexpected);
        Assert.AreEqual("abc", File.ReadAllText(original));
        Assert.AreEqual(2, tree.Downloads);
        Assert.IsTrue(tree.Service.ReceivedCalls().All(c =>
            c.GetMethodInfo().Name is nameof(ISftpService.GetFileInfoAsync) or nameof(ISftpService.DownloadDragPrefixAsync)));
    }

    [TestMethod]
    public async Task GrowingBatch_UsesEachOriginalLengthEvenWhenAppendsOutrunReads()
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        string folder = Directory.CreateDirectory(Path.Combine(tree.Root, "out")).FullName;
        var connections = Substitute.For<ISshConnectionService>();
        var client = Substitute.For<ISftpClientWrapper>();
        client.IsConnected.Returns(true);
        connections.GetClient(Arg.Any<Guid>()).Returns((ISshClientWrapper?)null);
        connections.GetSession(Arg.Any<Guid>()).Returns(call => new SshSession
        {
            SessionId = (Guid)call[0], Status = SessionStatus.Connected,
            ConnectionInfo = new() { Host = "test", Username = "user", AuthMethod = AuthMethod.Password },
        });
        RemoteFileInfo[] files = [tree.Add("/worker_camera.log", size: 4096), tree.Add("/worker_core.log", size: 28171),
            tree.Add("/worker_net.log", size: 6000), tree.Add("/capture.bin", size: 524289), tree.Add("/empty", size: 0)];
        var lengths = files.ToDictionary(f => f.FullPath, f => f.Size);
        client.GetEntryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            string path = (string)call[0];
            return new SftpEntry
            {
                FullName = path, Name = path[1..], HasSize = true, Length = lengths[path], IsRegularFile = true,
                LastWriteTime = DateTime.UnixEpoch.AddSeconds(lengths[path]),
            };
        });
        client.OpenAsync(Arg.Any<string>(), FileMode.Open, FileAccess.Read, Arg.Any<CancellationToken>()).Returns(call =>
        {
            string path = (string)call[0];
            long original = files.Single(file => file.FullPath == path).Size;
            return Task.FromResult<Stream>(new AppendingStream(original, () => lengths[path] += 32768));
        });
        await using var service = new SftpService(connections, _ => client);
        using var download = tree.Download(service: service);
        var updates = new List<RemoteDragUpdate>();
        download.Updated = updates.Add;
        await download.PrepareAsync(files);
        lengths["/worker_camera.log"] = 6144;
        lengths["/empty"] = 5;
        await WindowsDropDelivery.DeliverAsync(download, folder, Unexpected);
        foreach (var file in files)
        {
            byte[] actual = File.ReadAllBytes(Path.Combine(folder, file.Name));
            Assert.AreEqual(file.Size, actual.LongLength);
            Assert.IsTrue(actual.Select((value, index) => value == (byte)(index % 251)).All(matches => matches));
            Assert.IsGreaterThan(file.Size, lengths[file.FullPath]);
        }
        Assert.AreEqual(files.Length, updates.Count(u => u.Stage == RemoteDragStage.Completed));
        Assert.IsTrue(updates.All(u => u.Progress is null || (u.Progress.TotalBytes == u.Entry.Size &&
            u.Progress.BytesTransferred <= u.Entry.Size)));
    }

    private sealed class AppendingStream(long limit, Action append) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.IsTrue(Position + buffer.Length <= limit, "Do not request bytes past the advertised length.");
            append();
            int count = Math.Min(8179, buffer.Length);
            for (int i = 0; i < count; i++) buffer.Span[i] = (byte)((Position + i) % 251);
            Position += count;
            return ValueTask.FromResult(count);
        }
    }

    [TestMethod]
    [DataRow("cancel")]
    [DataRow("overwrite")]
    [DataRow("fail")]
    [DataRow("race")]
    [DataRow("changed")]
    public async Task FileCommit_RequiresLiveApprovalAndCompleteDownload(string mode)
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        var folder = Directory.CreateDirectory(Path.Combine(tree.Root, "out")).FullName;
        var path = Path.Combine(folder, "f");
        if (mode != "race") File.WriteAllText(path, "old");
        tree.Write = (cache, _) =>
        {
            if (mode is "changed" or "race") File.WriteAllText(path, "newcomer");
            return File.WriteAllTextAsync(cache, mode == "fail" ? "x" : "abc");
        };
        using var download = tree.Download();
        await download.PrepareAsync([tree.Add("/f")]);
        int questions = 0;
        Task Deliver() => WindowsDropDelivery.DeliverAsync(download, folder, (_, _) =>
        {
            questions++;
            return Task.FromResult(mode switch
            {
                "cancel" => DropConflictChoice.Cancel,
                "race" => DropConflictChoice.KeepBoth,
                "changed" when questions == 2 => DropConflictChoice.KeepBoth,
                _ => DropConflictChoice.Replace,
            });
        });
        if (mode == "fail") await Assert.ThrowsExactlyAsync<InvalidDataException>(Deliver);
        else if (mode == "cancel") await Assert.ThrowsExactlyAsync<OperationCanceledException>(Deliver);
        else await Deliver();
        Assert.AreEqual(mode == "changed" ? 2 : 1, questions);
        Assert.AreEqual(mode == "cancel" ? 0 : 1, tree.Downloads);
        Assert.AreEqual(mode switch { "overwrite" => "abc", "race" or "changed" => "newcomer", _ => "old" }, File.ReadAllText(path));
        if (mode is "changed" or "race") Assert.AreEqual("abc", File.ReadAllText(path + " (1)"));
        Assert.IsEmpty(Directory.GetFiles(folder, "*.tmp"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FolderConflict_MergeOrNumberWholeTree(bool merge)
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        var folder = Directory.CreateDirectory(Path.Combine(tree.Root, "out")).FullName;
        string old = Directory.CreateDirectory(Path.Combine(folder, "a.b")).FullName;
        File.WriteAllText(Path.Combine(old, "keep"), "other");
        using var download = tree.Download();
        var source = tree.Add("/a.b", directory: true);
        tree.Add("/a.b/empty", directory: true);
        tree.Add("/a.b/file");
        await download.PrepareAsync([source]);
        await WindowsDropDelivery.DeliverAsync(download, folder, (_, directory) =>
        {
            Assert.IsTrue(directory);
            return Task.FromResult(merge ? DropConflictChoice.Replace : DropConflictChoice.KeepBoth);
        });
        string dest = merge ? old : old + " (1)";
        Assert.IsTrue(Directory.Exists(Path.Combine(dest, "empty")));
        Assert.AreEqual("abc", File.ReadAllText(Path.Combine(dest, "file")));
        Assert.AreEqual("other", File.ReadAllText(Path.Combine(old, "keep")));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task OnlyRemoteReadDeniedOnNonLinkUsesFallback(bool link, bool localDenied)
    {
        using var tree = new RemoteDragDownloadTests.ExportTree();
        string folder = Directory.CreateDirectory(Path.Combine(tree.Root, "target")).FullName;
        using var download = tree.Download();
        await download.PrepareAsync([tree.Add("/f", link: link)]);
        tree.Write = (_, _) => throw (localDenied ? new UnauthorizedAccessException() : new VelaSftpPermissionDeniedException("denied"));
        int attempts = 0;
        tree.Service.TryReadDeniedDragFileAsync(Arg.Any<Guid>(), "/f", Arg.Any<string>(), 3,
            Arg.Any<IProgress<TransferProgress>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            attempts++;
            File.WriteAllBytes((string)call[2], [0, 255, 128]);
            return Task.FromResult(true);
        });
        Task Deliver() => WindowsDropDelivery.DeliverAsync(download, folder, Unexpected);
        if (localDenied) await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(Deliver);
        else if (link) await Assert.ThrowsExactlyAsync<VelaSftpPermissionDeniedException>(Deliver);
        else
        {
            await Deliver();
            Assert.AreSequenceEqual(new byte[] { 0, 255, 128 }, File.ReadAllBytes(Path.Combine(folder, "f")));
        }
        Assert.AreEqual(link || localDenied ? 0 : 1, attempts);
    }
}
