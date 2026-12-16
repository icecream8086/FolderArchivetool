using System.IO;
using System.Linq;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 分卷命名的边界：卷号超过 999 之后会变成 4 位数（.1000），
/// 而原来的正则与字符串排序只认 3 位数 —— 这类“看起来不可能到”的边界最容易被漏掉。
public class VolumeBoundaryTests
{
    [Fact]
    public void VolumeName_Beyond999_IsStillRecognized()
    {
        Assert.True(Volumes.LooksLikeVolume("x.tar.zst.1000"));
        Assert.True(Volumes.LooksLikeVolume("a.tar.zst.1001"));
        Assert.Equal("x.tar.zst", Volumes.VolRxRemove("x.tar.zst.1000"));
    }

    [Fact]
    public void Resolve_WorksBeyond999Volumes()
    {
        using var tmp = new TempDir();
        for (int i = 1; i <= 1001; i++)
            File.WriteAllText(Path.Combine(tmp.Path, "big.tar.zst." + i.ToString("000")), "x");

        var fromLast = Volumes.Resolve(new SystemFileSystem(), Path.Combine(tmp.Path, "big.tar.zst.1001"));
        Assert.Equal(1001, fromLast.Count);
        Assert.EndsWith("big.tar.zst.001", fromLast[0]);
        Assert.EndsWith("big.tar.zst.1001", fromLast[^1]);        // 数字序，不是字符串序
        Assert.EndsWith("big.tar.zst.999", fromLast[998]);
    }
}
