using System;
using System.IO;
using System.Linq;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 路径/后缀规则与“舞台（分卷链）”的纯单元测试。
public class PathRuleTests
{
    [Fact]
    public void SegmentsPath_IsSameForBaseAndAnyVolume()
    {
        Assert.Equal("x.tar.zst.segments.json", Segments.PathFor("x.tar.zst"));
        Assert.Equal("x.tar.zst.segments.json", Segments.PathFor("x.tar.zst.001"));
        Assert.Equal("x.tar.zst.segments.json", Segments.PathFor("x.tar.zst.1000"));
        Assert.Equal("dir/x.tar.zst.segments.json", Segments.PathFor("dir/x.tar.zst.0007"));
    }

    [Fact]
    public void VolumeSuffix_IsStrippedExactlyOnce()
    {
        Assert.Equal("x.tar.zst", Volumes.VolRxRemove("x.tar.zst.001"));
        Assert.Equal("x.tar.zst", Volumes.VolRxRemove("x.tar.zst.1000"));
        Assert.Equal("x.tar.zst", Volumes.VolRxRemove("x.tar.zst"));          // 不是卷：原样返回
        Assert.Equal("x.tar.zst.segments.json", Volumes.VolRxRemove("x.tar.zst.segments.json"));
    }

    [Fact]
    public void LooksLikeVolume_AcceptsOnlyThreeOrMoreDigits()
    {
        Assert.True(Volumes.LooksLikeVolume("x.tar.zst.001"));
        Assert.True(Volumes.LooksLikeVolume("x.tar.zst.1000"));
        Assert.False(Volumes.LooksLikeVolume("x.tar.zst.1"));      // 我们从不写 1 位
        Assert.False(Volumes.LooksLikeVolume("x.tar.zst"));
        Assert.False(Volumes.LooksLikeVolume("x.tar.zst.segments.json"));
    }

    [Fact]
    public void Resolve_AnyEntryPoint_GivesSameOrderedChain()
    {
        using var tmp = new TempDir();
        for (int i = 1; i <= 12; i++)
            File.WriteAllText(Path.Combine(tmp.Path, "a.tar.zst." + i.ToString("000")), "x");

        var first = Volumes.Resolve(new SystemFileSystem(), Path.Combine(tmp.Path, "a.tar.zst.001"));
        var middle = Volumes.Resolve(new SystemFileSystem(), Path.Combine(tmp.Path, "a.tar.zst.006"));
        var last = Volumes.Resolve(new SystemFileSystem(), Path.Combine(tmp.Path, "a.tar.zst.012"));

        Assert.Equal(12, first.Count);
        Assert.Equal(first, middle);
        Assert.Equal(first, last);
        Assert.Equal(Enumerable.Range(1, 12).Select(i => "a.tar.zst." + i.ToString("000")),
                     first.Select(f => Path.GetFileName(f)));
    }

    [Fact]
    public void Resolve_WithGap_ReturnsOnlyExistingVolumesInOrder()
    {
        using var tmp = new TempDir();
        foreach (var i in new[] { 1, 2, 4, 5 })
            File.WriteAllText(Path.Combine(tmp.Path, "g.tar.zst." + i.ToString("000")), "x");

        var list = Volumes.Resolve(new SystemFileSystem(), Path.Combine(tmp.Path, "g.tar.zst.004"));
        Assert.Equal(new[] { "g.tar.zst.001", "g.tar.zst.002", "g.tar.zst.004", "g.tar.zst.005" },
                     list.Select(f => Path.GetFileName(f)).ToArray());
    }

    [Fact]
    public void Resolve_NonVolumeInput_ReturnsItAsIs()
    {
        using var tmp = new TempDir();
        var single = Path.Combine(tmp.Path, "one.tar.zst");
        File.WriteAllText(single, "x");
        var list = Volumes.Resolve(new SystemFileSystem(), single);
        Assert.Single(list);
        Assert.Equal(single, list[0]);
    }

    [Fact]
    public void ResolveEntry_BaseName_FallsBackTo001_WhenBaseMissing()
    {
        using var tmp = new TempDir();
        var fs = new SystemFileSystem();
        var basePath = Path.Combine(tmp.Path, "b.tar.zst");
        var v1 = basePath + ".001";
        File.WriteAllText(v1, "x");
        Assert.Equal(v1, Volumes.ResolveEntry(fs, basePath));
        Assert.Equal(v1, Volumes.ResolveEntry(fs, v1));
        var nope = Path.Combine(tmp.Path, "nope.tar.zst");
        Assert.Equal(nope, Volumes.ResolveEntry(fs, nope));
    }

    [Fact]
    public void Missing_ReportsFirstAndMiddleGaps()
    {
        using var tmp = new TempDir();
        foreach (var i in new[] { 2, 4, 5 }) File.WriteAllText(Path.Combine(tmp.Path, "m.tar.zst." + i.ToString("000")), "x");
        var set = Volumes.Resolve(new SystemFileSystem(), Path.Combine(tmp.Path, "m.tar.zst.004"));
        Assert.Equal(new[] { 1, 3 }, Volumes.Missing(set));
        Assert.Equal(new[] { 2 }, Volumes.Missing(new[] { "x.tar.zst.001", "x.tar.zst.003" }));
        Assert.Empty(Volumes.Missing(new[] { "x.tar.zst.001", "x.tar.zst.002" }));
    }

    [Fact]
    public void TarEofTail_AppendsExactly1024ZeroBytes_OnClose()
    {
        var inner = new MemoryStream();
        var tail = new Engine.TailEofStream(inner);
        var data = new byte[] { 1, 2, 3, 4, 5 };
        tail.Write(data, 0, data.Length);
        tail.Dispose();

        var bytes = inner.ToArray();
        Assert.Equal(data.Length + 1024, bytes.Length);
        Assert.Equal(data, bytes.Take(data.Length).ToArray());
        Assert.True(bytes.Skip(data.Length).All(b => b == 0));
    }

    [Fact]
    public void NormalizeDir_KeepsDriveRoot_ButTrimsNormalTrailingSeparator()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        Assert.Equal(root, PathRules.NormalizeDir(root));
        var dir = Path.Combine(root, "fa-norm-test");
        Assert.Equal(dir.TrimEnd('\\', '/'), PathRules.NormalizeDir(dir + Path.DirectorySeparatorChar));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a\\b")]
    [InlineData("a/b")]
    [InlineData("bad:name")]
    public void SafeExtractBaseName_RejectsNonSingleSegment(string bad)
        => Assert.Throws<JobException>(() => PathRules.SafeExtractBaseName(bad));

    [Fact]
    public void SafeExtractBaseName_AcceptsNormalFolderName()
        => Assert.Equal("2026 归档", PathRules.SafeExtractBaseName("2026 归档"));
}