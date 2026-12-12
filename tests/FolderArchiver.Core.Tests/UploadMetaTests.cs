using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 上传元数据：Content-Type 按扩展名给准，Content-Disposition 让浏览器直接下载。
/// 之前流式上传两项都不设 → 对象没有 Content-Type，公开链接被当 txt 打开。
public class UploadMetaTests
{
    [Theory]
    [InlineData("a.tar.zst", "application/zstd")]
    [InlineData("archives/p2_20261211_190649.tar.zst", "application/zstd")]
    [InlineData("p2.tar.zst.007", "application/zstd")]      // 分卷：按去掉 .007 的名字判断
    [InlineData("x.zst", "application/zstd")]
    [InlineData("x.tar.gz", "application/gzip")]
    [InlineData("x.tar", "application/x-tar")]
    [InlineData("x.zip", "application/zip")]
    [InlineData("m.json", "application/json")]
    [InlineData("notes.txt", "text/plain; charset=utf-8")]
    [InlineData("readme.md", "text/markdown; charset=utf-8")]
    [InlineData("blob", "application/octet-stream")]
    [InlineData("blob.bin", "application/octet-stream")]
    public void ContentType_ByExtension(string key, string expect)
        => Assert.Equal(expect, UploadMeta.ContentType(key));

    [Fact]
    public void Disposition_IsAttachmentWithFileName()
    {
        var d = UploadMeta.ContentDisposition("archives/p2_20261211_190649.tar.zst");
        Assert.StartsWith("attachment;", d);
        Assert.Contains("filename=\"p2_20261211_190649.tar.zst\"", d);
    }

    [Fact]
    public void Disposition_VolumeKeepsBaseName()
    {
        var d = UploadMeta.ContentDisposition("p2.tar.zst.012");
        Assert.Contains("filename=\"p2.tar.zst\"", d);   // 分卷下载下来还是完整名字
    }

    [Fact]
    public void Disposition_NonAsciiFallsBackToRfc5987()
    {
        var d = UploadMeta.ContentDisposition("中文 归档.tar.zst");
        Assert.Contains("filename=\"", d);
        Assert.Contains("filename*=UTF-8''", d);           // 中文名不会丢
        Assert.DoesNotContain("\u4e2d", d.Split("filename*=")[0]);   // ASCII 段里不出现原始中文
    }

    [Fact]
    public void Disposition_EscapesQuotes()
    {
        var d = UploadMeta.ContentDisposition("a\"b.tar.zst");
        Assert.DoesNotContain("filename=\"a\"b", d);
        Assert.Contains("filename*=UTF-8''", d);
    }

    [Fact]
    public void BaseName_StripsVolumeSuffixOnlyForDigits()
    {
        Assert.Equal("p2.tar.zst", UploadMeta.BaseName("p2.tar.zst.007"));
        Assert.Equal("p2.tar.zst", UploadMeta.BaseName("p2.tar.zst"));
        Assert.Equal("a.b.tar.zst", UploadMeta.BaseName("a.b.tar.zst"));
    }
}
