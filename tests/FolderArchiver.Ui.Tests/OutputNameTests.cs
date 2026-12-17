using System;
using System.IO;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 输出文件名的状态机：留空走时间戳、手填走手填、**目标已存在绝不覆盖**（加 _2/_3…），
/// 以及界面预览“将输出：…”必须和真正会写出的名字一致。
public class OutputNameTests
{
    static readonly DateTime T0 = new(2026, 12, 11, 19, 45, 12);

    [Fact]
    public void EmptyField_UsesLeafAndTimestamp()
        => Assert.Equal("tree_20261211_194512.tar.zst", OutputName.Resolve(null, "tree", T0));

    [Fact]
    public void EmptyField_AlsoUsesTimestamp_WhenFieldIsWhitespace()
        => Assert.Equal("tree_20261211_194512.tar.zst", OutputName.Resolve("   ", "tree", T0));

    [Fact]
    public void ManualName_Wins_AndGetsExtension()
{
        Assert.Equal("mine.tar.zst", OutputName.Resolve("mine", "tree", T0));
        Assert.Equal("mine.tar.zst", OutputName.Resolve("mine.tar.zst", "tree", T0));
        Assert.Equal("mine.zst", OutputName.Resolve("mine.zst", "tree", T0));
    }

    [Fact]
    public void ManualName_DropsDirectoryPart()
        => Assert.Equal("a.tar.zst", OutputName.Resolve(@"C:\x\a.tar.zst", "tree", T0));

    [Fact]
    public void ExistingTarget_IsRenamed_NotOverwritten()
    {
        var taken = new[] { "tree_20261211_194512.tar.zst", "mine.tar.zst" };
        Func<string, bool> exists = n => Array.IndexOf(taken, n) >= 0;

        Assert.Equal("tree_20261211_194512_2.tar.zst", OutputName.Resolve(null, "tree", T0, exists));
        Assert.Equal("mine_2.tar.zst", OutputName.Resolve("mine.tar.zst", "tree", T0, exists));
    }

    [Fact]
    public void ManualZstName_Collision_AppendsSuffixBeforeZst()
    {
        var taken = new[] { "mine.zst", "mine_2.zst" };
        Func<string, bool> exists = n => Array.IndexOf(taken, n) >= 0;
        Assert.Equal("mine_3.zst", OutputName.Resolve("mine.zst", "tree", T0, exists));
        Assert.Equal("mine_2.zst", OutputName.Resolve("mine.zst", "tree", T0, n => n == "mine.zst"));
    }

    [Fact]
    public void ManualZstName_Uppercase_PreservesSuffix()
    {
        Assert.Equal("X_2.ZST", OutputName.Resolve("X.ZST", "tree", T0, n => n == "X.ZST"));
    }

    [Fact]
    public void ExistingSuffixes_AdvanceUntilFree()
{
        var taken = new[] { "x.tar.zst", "x_2.tar.zst", "x_3.tar.zst" };
        Func<string, bool> exists = n => Array.IndexOf(taken, n) >= 0;
        Assert.Equal("x_4.tar.zst", OutputName.Resolve("x.tar.zst", "tree", T0, exists));
    }

    [Fact]
    public void Peek_MatchesResolve_AndReportsRenameFlag()
{
        var taken = new[] { "x.tar.zst" };
        Func<string, bool> exists = n => Array.IndexOf(taken, n) >= 0;

        var free = OutputName.Peek(null, "tree", T0, n => false);
        Assert.Equal(OutputName.Resolve(null, "tree", T0, n => false), free.FileName);
        Assert.False(free.Manual);
        Assert.False(free.Renamed);

        var clash = OutputName.Peek("x.tar.zst", "tree", T0, exists);
        Assert.Equal("x_2.tar.zst", clash.FileName);
        Assert.True(clash.Manual);
        Assert.True(clash.Renamed);
    }

    [Fact]
    public void ManualName_WithInvalidPathChar_IsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => OutputName.FromUser("bad:name"));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("lpt9.tar.zst")]
    public void ManualName_WindowsReservedDevice_IsRejected(string name)
    {
        Assert.Throws<InvalidOperationException>(() => OutputName.FromUser(name));
    }

    [Fact]
    public void EmptyLeaf_FallsBackToArchive()
        => Assert.Equal("archive_20261211_194512.tar.zst", OutputName.Resolve(null, "", T0));

    [Fact]
    public void TimestampAdvancesEverySecond()
{
        var a = OutputName.Resolve(null, "tree", T0);
        var b = OutputName.Resolve(null, "tree", T0.AddSeconds(1));
        Assert.NotEqual(a, b);        // 上一次运行的名字不会“粘”到下一次
    }
}