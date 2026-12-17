using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// S3 的 key 规则：逻辑 key 进、前缀只加一次、幂等（曾出现 archives/archives 双前缀）
public class S3KeyTests
{
    static S3Config Cfg(string prefix = "archives/") => new() { Prefix = prefix, Bucket = "b", Endpoint = "http://x" };

    [Fact]
    public void ObjectKey_AddsPrefixOnce()
    {
        var c = Cfg();
        Assert.Equal("archives/a/b.tar.zst", c.ObjectKey("a/b.tar.zst"));
    }

    [Fact]
    public void ObjectKey_IsIdempotent()
    {
        var c = Cfg();
        Assert.Equal("archives/x.tar.zst", c.ObjectKey("archives/x.tar.zst"));
        Assert.Equal("archives/x.tar.zst", c.ObjectKey("/archives/x.tar.zst"));
    }

    [Fact]
    public void ObjectKey_EmptyPrefix_ReturnsPlain()
    {
        Assert.Equal("x/y.bin", Cfg("").ObjectKey("x/y.bin"));
        Assert.Equal("x/y.bin", Cfg("").ObjectKey("/x/y.bin"));
    }

    [Fact]
    public void ObjectKey_PrefixLooksLikeKeyPrefix_StillSingle()
    {
        var c = Cfg("backup");
        Assert.Equal("backup/x.tar.zst", c.ObjectKey("x.tar.zst"));
        Assert.Equal("backup/x.tar.zst", c.ObjectKey("backup/x.tar.zst"));
    }

    [Fact]
    public void ResolveKey_PublicUrl_StripsHostAndPrefix()
    {
        var c = new S3Config { Bucket = "28floder", Prefix = "archives/" };
        const string url = "https://l4d2map.hexgrid.ink/archives/p2_20261211_190649.tar.zst";
        Assert.Equal("p2_20261211_190649.tar.zst", c.ResolveKey(url));
        Assert.Equal("archives/p2_20261211_190649.tar.zst", c.ObjectKey(url));
    }

    [Fact]
    public void ResolveKey_PathStyleEndpoint_StripsBucketAndQuery()
    {
        var c = new S3Config { Bucket = "28floder", Prefix = "archives/" };
        const string url = "https://acc.r2.cloudflarestorage.com/28floder/archives/x.tar.zst?X-Amz-Expires=60#top";
        Assert.Equal("x.tar.zst", c.ResolveKey(url));
        Assert.Equal("archives/x.tar.zst", c.ObjectKey(url));
    }

    [Fact]
    public void ResolveKey_S3Url_WithOrWithoutPrefix()
    {
        var c = new S3Config { Bucket = "28floder", Prefix = "archives/" };
        Assert.Equal("x.tar.zst", c.ResolveKey("s3://28floder/archives/x.tar.zst"));
        Assert.Equal("x.tar.zst", c.ResolveKey("s3://28floder/x.tar.zst"));
        Assert.Equal("archives/x.tar.zst", c.ObjectKey("s3://28floder/x.tar.zst"));
    }

    [Fact]
    public void ResolveKey_PublicUrl_PercentDecodes()
    {
        var c = new S3Config { Bucket = "b", Prefix = "archives/" };
        Assert.Equal("a b.tar.zst", c.ResolveKey("https://cdn.example.com/archives/a%20b.tar.zst"));
    }

    [Fact]
    public void ResolveKey_PlainKey_Unchanged()
    {
        var c = new S3Config { Bucket = "b", Prefix = "archives/" };
        Assert.Equal("archives/x.tar.zst", c.ResolveKey("archives/x.tar.zst"));
        Assert.Equal("a/b.tar.zst", c.ResolveKey("/a/b.tar.zst"));
        Assert.Equal("archives/b/x", c.ObjectKey("b/x"));
        Assert.Equal("archives/archives/x", c.ObjectKey("archives/archives/x"));
    }

    [Fact]
    public void ObjectKey_ParseNormalizesAndRejectsIllegal()
    {
        Assert.Equal("a/b", ObjectKey.Parse("/a/b").Value);
        Assert.Equal("x.tar.zst.001", ObjectKey.Parse("x.tar.zst").Append(".001").Value);
        Assert.Throws<JobException>(() => ObjectKey.Parse(""));
        Assert.Throws<JobException>(() => ObjectKey.Parse("/"));
        Assert.Throws<JobException>(() => ObjectKey.Parse("a\0b"));
    }
}
