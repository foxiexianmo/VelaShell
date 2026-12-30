using System.IO.Pipelines;
using System.Text;
using VelaShell.Infrastructure.Ssh;

namespace VelaShell.Infrastructure.Tests.Ssh;

/// <summary>
/// <see cref="VelaSshClientWrapper.PumpRecordsAsync" />:按分隔字节切原始字节,不解码、不认 \r;
/// 记录跨分段也拼得起来,最后一条没有分隔符照样交出,超长的整条丢掉。
/// </summary>
[TestClass]
public sealed class CommandRecordPumpTests
{
    [TestMethod]
    [DataRow("", 0, 0L)]
    [DataRow("vela-upload-done\n", 0, 0L)]
    [DataRow("vela-upload-ready\n", 1, 0L)]
    [DataRow("banner\nvela-upload-ready\nvela-upload-ready\nvela-upload-done\n", 1, 1L)]
    public async Task Upload_RequiresReadyBeforeSendingAndDoneAfterEof(string output, int sends, long commits)
    {
        var pipe = new Pipe();
        int sent = 0;
        Task<long> pump = VelaSshClientWrapper.PumpUploadAsync(pipe.Reader, async () =>
        {
            await Task.Yield();
            sent++;
        }, default);
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(output));
        await pipe.Writer.CompleteAsync();
        long received = await pump;
        await pipe.Reader.CompleteAsync();
        Assert.AreEqual(sends, sent);
        Assert.AreEqual(commits, received);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(300017)]
    public async Task Upload_UsesBinaryStdinAndReportsCumulativeBytes(int size)
    {
        byte[] bytes = new byte[size];
        new Random(672).NextBytes(bytes);
        using var input = new MemoryStream(bytes);
        using var received = new MemoryStream();
        var pipe = new Pipe();
        List<ulong> progress = [];
        Task read = pipe.Reader.CopyToAsync(received);
        await VelaSshClientWrapper.SendUploadBytesAsync(input, pipe.Writer, progress.Add, default);
        await pipe.Writer.CompleteAsync();
        await read;
        await pipe.Reader.CompleteAsync();
        Assert.AreSequenceEqual(bytes, received.ToArray());
        Assert.AreEqual((ulong)size, progress.LastOrDefault());
        Assert.AreEqual((size + 65535) / 65536, progress.Count);
    }

    [TestMethod]
    public async Task Upload_StopsWhenRemoteReaderHasClosed()
    {
        var pipe = new Pipe();
        await pipe.Reader.CompleteAsync();
        using var input = new MemoryStream([255]);
        await Assert.ThrowsExactlyAsync<EndOfStreamException>(() =>
            VelaSshClientWrapper.SendUploadBytesAsync(input, pipe.Writer, _ => Assert.Fail(), default));
        await pipe.Writer.CompleteAsync();
    }

    [TestMethod]
    public async Task BinaryPump_RetainsAllBytesAcrossSuspensionsAndLargeRecords()
    {
        var pipe = new Pipe();
        var expected = new byte[300017];
        new Random(312).NextBytes(expected);
        Array.Fill(expected, (byte)0xff, 0, 100000);
        using var result = new MemoryStream();
        var pump = VelaSshClientWrapper.PumpBytesAsync(pipe.Reader, async block =>
        {
            await Task.Yield();
            await result.WriteAsync(block);
        }, default);
        await pipe.Writer.WriteAsync(expected.AsMemory(0, 200000));
        await pipe.Writer.WriteAsync(expected.AsMemory(200000));
        await pipe.Writer.CompleteAsync();
        await pump;
        await pipe.Reader.CompleteAsync();
        Assert.AreSequenceEqual(expected, result.ToArray());
    }

    [TestMethod]
    public async Task SplitsOnTheSeparatorOnly_KeepingCarriageReturnsAndRawBytes()
    {
        byte[] gbk = [0xD6, 0xD0, 0xCE, 0xC4];
        List<byte[]> records = await PumpAsync([
            [.. "f\t/a\r"u8.ToArray(), (byte)'\n'],
            [.. "d\t/b"u8.ToArray(), 0, .. "c"u8.ToArray(), (byte)'\n', (byte)'f'],
            [.. "\t/"u8.ToArray(), .. gbk, (byte)'\n', .. "tail"u8.ToArray()],
        ]);

        Assert.HasCount(4, records);
        Assert.AreEqual("f\t/a\r", Encoding.ASCII.GetString(records[0]), "\\r 是内容,不是行尾");
        Assert.AreSequenceEqual(new byte[] { (byte)'d', (byte)'\t', (byte)'/', (byte)'b', 0, (byte)'c' }, records[1]);
        byte[] expected = [(byte)'f', (byte)'\t', (byte)'/', .. gbk];
        Assert.AreSequenceEqual(expected, records[2], "跨分段的记录拼得起来,字节原样");
        Assert.AreEqual("tail", Encoding.ASCII.GetString(records[3]), "最后一条没有分隔符也交出");
    }

    [TestMethod]
    public async Task ARecordLongerThanTheCap_IsDroppedWhole()
    {
        byte[] huge = [.. Enumerable.Repeat((byte)'x', VelaSshClientWrapper.MaxRecordBytes + 10)];
        List<byte[]> records = await PumpAsync([
            "ok\n"u8.ToArray(),
            huge[..(huge.Length / 2)],
            [.. huge[(huge.Length / 2)..], (byte)'\n', .. "after\n"u8.ToArray()],
        ]);

        Assert.AreSequenceEqual(["ok", "after"], records.Select(static r => Encoding.ASCII.GetString(r)).ToList());
    }

    private static async Task<List<byte[]>> PumpAsync(byte[][] chunks)
    {
        var pipe = new Pipe();
        var records = new List<byte[]>();
        Task<long> pump = VelaSshClientWrapper.PumpRecordsAsync(pipe.Reader, (byte)'\n', record =>
        {
            records.Add(record.ToArray());
            return ValueTask.CompletedTask;
        }, CancellationToken.None);
        foreach (byte[] chunk in chunks)
        {
            await pipe.Writer.WriteAsync(chunk);
        }
        await pipe.Writer.CompleteAsync();
        long count = await pump.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(records.Count, count);
        return records;
    }
}
