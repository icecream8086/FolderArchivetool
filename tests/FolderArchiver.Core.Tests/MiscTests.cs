using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 剩下这些是“能真跑一遍”的白盒补充：文件布局、路径解析、i18n 键一致性。
public class MiscTests
{
    [Fact]
    public void I18n_KeyDrift_IsEmpty()
    {
        // 中英键集合必须完全对齐（缺键时 T() 会静默回退中文，最难查）
        Assert.Empty(I18n.KeyDrift());
    }

    [Fact]
    public void I18n_UnknownKey_ReturnsKeyItself()
        => Assert.Equal("no.such.key", I18n.T("no.such.key"));

    [Theory]
    [InlineData("x.tar.zst.001", true)]
    [InlineData("x.tar.zst.123", true)]
    [InlineData("x.tar.zst", false)]
    [InlineData("x.tar.zst.segments.json", false)]
    public void Volumes_LooksLikeVolume(string name, bool expected)
        => Assert.Equal(expected, Volumes.LooksLikeVolume(name));

    [Fact]
    public void Volumes_ResolveFromAnyVolumePath()
    {
        using var tmp = new TempDir();
        for (int i = 1; i <= 3; i++)
            tmp.Write($"a.tar.zst.{i:000}", $"part{i}");
        var list = Volumes.Resolve(new SystemFileSystem(), Path.Combine(tmp.Path, "a.tar.zst.002"));
        Assert.Equal(3, list.Count);
        Assert.EndsWith("a.tar.zst.001", list[0]);
        Assert.EndsWith("a.tar.zst.003", list[^1]);
    }

    [Fact]
    public void Segments_RoundTrip()
    {
        using var tmp = new TempDir();
        var archive = Path.Combine(tmp.Path, "x.tar.zst");
        var info = new SegmentsInfo { Created = "now", TotalBytes = 1234 };
        info.Segments.Add(new SegmentsInfo.Segment { Offset = 0, Length = 1000, Files = 10 });
        info.Segments.Add(new SegmentsInfo.Segment { Offset = 1000, Length = 234, Files = 2 });

        Segments.Save(new SystemFileSystem(), archive, info);
        Assert.True(File.Exists(Segments.PathFor(archive)));

        var back = Segments.Load(new SystemFileSystem(), archive);
        Assert.NotNull(back);
        Assert.Equal(2, back.Segments.Count);
        Assert.Equal(1234, back.TotalBytes);
        Assert.Equal(1000, back.Segments[1].Offset);
        Assert.Contains("offset", Segments.ToJson(info), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Settings_ResolvePath_ExpandsEnvVars()
    {
        Environment.SetEnvironmentVariable("FA_TEST_DIR", @"C:\fa-test-target");
        var resolved = Settings.ResolvePath("%FA_TEST_DIR%/sub");
        Assert.Contains("fa-test-target", resolved, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("sub", resolved.Replace('\\', '/'));
    }

    [Fact]
    public void Engine_AnsiSafe_RejectsEmoji_AndAcceptsAscii()
    {
        Assert.True(Engine.AnsiSafe("plain/name.txt"));
        // 非 BMP（emoji）在任何 ANSI 代码页都表示不了 —— bsdtar 会崩，必须能识别出来
        Assert.False(Engine.AnsiSafe("f\uD83D\uDE00.txt"));
        // 中文是否可表示取决于系统 ACP：与 Engine.AnsiCodePage 的严格编码结果一致
        bool expected = true;
        try
        {
            var enc = System.Text.Encoding.GetEncoding(Engine.AnsiCodePage,
                System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ReplacementFallback);
            enc.GetBytes("中文.txt");
        }
        catch { expected = false; }
        Assert.Equal(expected, Engine.AnsiSafe("中文.txt"));
    }

    [Fact]
    public void GitIgnore_CountsRulesIncludingNegations()
    {
        using var tmp = new TempDir();
        var gi = tmp.Write(".gitignore", "bin/\n*.log\n# comment\n!keep.log\n");
        var result = GitIgnoreSupport.Load(new SystemFileSystem(), gi);
        Assert.Equal(3, result.Rules);            // bin/ + *.log + !keep.log（注释不算）
        Assert.Equal(1, result.Negations);

        var filter = GitIgnoreSupport.Filter(new SystemFileSystem(), gi)!;
        Assert.True(filter("bin", true));          // 目录被忽略
        Assert.True(filter("a.log", false));
        Assert.False(filter("keep.log", false));   // 取反规则生效（轮子保证）
    }

    [Fact]
    public void Manifest_Scan_CountsFilesAndBytes()
    {
        using var tmp = new TempDir();
        tmp.Write("a.txt", "12345");
        tmp.Write("sub/b.txt", "1234567890");
        var (files, truncated, bytes) = Manifest.Scan(new SystemFileSystem(), tmp.Path, Array.Empty<string>());
        Assert.False(truncated);
        Assert.Equal(2, files.Count);
        Assert.Equal(15, bytes);
    }
}
