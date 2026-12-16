using System;
using System.IO;
using System.Linq;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 这一批是“忽略规则一致性”的钉子：
/// 1) 路径按**段**匹配（"bin" 不该吃掉 "binary.txt"）
/// 2) 归档/清单用的是同一套忽略集合
/// 3) 嵌套 .gitignore 明确不支持 + 告警（不静默）
/// 4) 忽略项数量不再有上限（大目录靠“强制清单模式”避开命令行长度限制）
public class IgnoreConsistencyTests
{
    [Theory]
    [InlineData("bin", "bin", true)]
    [InlineData("bin", "bin/a.dll", true)]
    [InlineData("bin", "binary.txt", false)]
    [InlineData("bin", "binx/a", false)]
    [InlineData("build/out", "build/out/x.txt", true)]
    public void PathRules_MatchBySegment(string root, string rel, bool expect)
        => Assert.Equal(expect, PathRules.UnderRoot(rel, root));

    [Fact]
    public void ManifestScan_UsesSameSegmentRule()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "binary.txt"), "x");
        Directory.CreateDirectory(Path.Combine(tmp.Path, "bin"));
        File.WriteAllText(Path.Combine(tmp.Path, "bin", "a.dll"), "x");
        File.WriteAllText(Path.Combine(tmp.Path, "keep.txt"), "x");

        var (files, _, _) = Manifest.Scan(new SystemFileSystem(), tmp.Path, new[] { "bin" });
        var names = files.Select(f => f.Path).ToArray();
        Assert.Contains("binary.txt", names);        // 前缀相同但不该被忽略
        Assert.Contains("keep.txt", names);
        Assert.DoesNotContain("bin/a.dll", names);    // 真的在 bin/ 下 → 忽略
    }

    [Fact]
    public void ManifestScan_IgnoresAreTheArchivedIgnoreSet()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "build"));
        File.WriteAllText(Path.Combine(tmp.Path, "a.log"), "x");
        File.WriteAllText(Path.Combine(tmp.Path, "keep.log"), "x");
        File.WriteAllText(Path.Combine(tmp.Path, "build", "o.txt"), "x");
        File.WriteAllText(Path.Combine(tmp.Path, "x.cs"), "x");
        var gi = tmp.Write(".gitignore", "*.log\n!keep.log\nbuild/\n");

        var scan = Engine.ScanSource(new SystemFileSystem(), tmp.Path, GitIgnoreSupport.Filter(new SystemFileSystem(), gi), 20, null, collect: true);
        var (files, _, _) = Manifest.Scan(new SystemFileSystem(), tmp.Path, scan.IgnoredRoots);
        var names = files.Select(f => f.Path).ToArray();
        Assert.DoesNotContain("a.log", names);        // 归档里没有，清单里也不能有
        Assert.DoesNotContain("build/o.txt", names);
        Assert.Contains("keep.log", names);
        Assert.Contains("x.cs", names);
    }

    [Fact]
    public void NestedGitignore_IsReportedAsUnsupported()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "sub"));
        var rootGi = tmp.Write(".gitignore", "*.log\n");
        tmp.Write(Path.Combine("sub", ".gitignore"), "*.tmp\n");

        var res = GitIgnoreSupport.Load(new SystemFileSystem(), rootGi);
        Assert.Contains(res.Warnings, w => w.Contains("嵌套") || w.Contains("nested"));

        // 且行为是“只应用根规则”：sub/a.tmp 不被忽略，sub/a.log 被忽略
        var f = GitIgnoreSupport.Filter(new SystemFileSystem(), rootGi)!;
        Assert.False(f("sub/a.tmp", false));
        Assert.True(f("sub/a.log", false));
    }

    [Fact]
    public void IgnoredRoots_HasNoCap()
    {
        using var tmp = new TempDir();
        for (int i = 0; i < 4200; i++) File.WriteAllText(Path.Combine(tmp.Path, "g" + i + ".log"), "x");
        var gi = tmp.Write(".gitignore", "*.log\n");

        var scan = Engine.ScanSource(new SystemFileSystem(), tmp.Path, GitIgnoreSupport.Filter(new SystemFileSystem(), gi), 20, null, collect: false);
        Assert.Equal(4200, scan.IgnoredRoots.Count);       // 不再截断到 4096
    }
}
