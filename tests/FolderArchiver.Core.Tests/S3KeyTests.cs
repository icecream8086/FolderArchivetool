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
}
