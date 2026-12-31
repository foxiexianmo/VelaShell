using System.Text;
using VelaShell.Core.Sftp;
using VelaShell.Services;

namespace VelaShell.Tests.Services;

[TestClass]
public sealed class RemoteEditorPreviewTests
{
    [TestMethod]
    [DataRow("utf-8")]
    [DataRow("utf-16")]
    [DataRow("utf-16BE")]
    [DataRow("gbk")]
    public void CutMidCharacter_DecodesFromNextLine(string charset)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = Encoding.GetEncoding(charset);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("日志一\r\n最后一条消息")];
        int offset = encoding.GetPreamble().Length + 1;
        var tail = new RemoteFileTail(bytes.Length, bytes, bytes[offset..]);
        RemoteEditorPreview data = RemoteEditorPreview.Decode(tail, encoding);
        Assert.AreEqual("最后一条消息", data.Text);
        Assert.IsFalse(data.PartialLine);
        RemoteEditorPreview whole = RemoteEditorPreview.Decode(new RemoteFileTail(bytes.Length, [], bytes), encoding);
        Assert.AreEqual("日志一\r\n最后一条消息", whole.Text);
    }

    [TestMethod]
    public void LongLineWithoutBom_RemovesOnlyBrokenUtf8Prefix()
    {
        string text = new string('x', 512 * 1024 - 8) + "中文";
        byte[] bytes = Encoding.UTF8.GetBytes("截" + text);
        RemoteEditorPreview data = RemoteEditorPreview.Decode(new RemoteFileTail(bytes.Length, bytes[..16], bytes[1..]), Encoding.Latin1);
        Assert.IsTrue(data.PartialLine);
        Assert.AreEqual(text, data.Text);
    }

    [TestMethod]
    public void IncompleteUtf8AtEnd_DoesNotChangeEncodingOfEarlierLines()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("日志中文最新");
        var tail = new RemoteFileTail(bytes.Length - 1, [], bytes[..^1]);
        RemoteEditorPreview data = RemoteEditorPreview.Decode(tail, Encoding.Latin1);
        Assert.AreEqual("日志中文最", data.Text);
    }

    [TestMethod]
    public void BinaryHeaderOrTail_IsNotDisplayedAsText()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => RemoteEditorPreview.Decode(new RemoteFileTail(1024, [0], [65]), null));
        Assert.ThrowsExactly<InvalidDataException>(() => RemoteEditorPreview.Decode(new RemoteFileTail(1024, [65], [0]), null));
    }
}
