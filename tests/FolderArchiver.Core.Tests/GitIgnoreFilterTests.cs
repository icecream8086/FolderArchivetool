using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 排除规则：**只支持 .gitignore**（自定义模式已移除）。
/// 语义完全交给 MAB.DotIgnore（轮子）：取反 `!`、目录 `dir/`、锚定 `/x`、`**` 都按规范；
/// 我们只在扫描期用一个**纯谓词**过滤，因此重复应用结果不变（幂等）。
public class GitIgnoreFilterTests
{
    static (TempDir tmp, Func<string, bool, bool> filter) Setup(string rules)
    {
        var tmp = new TempDir();
        var gi = tmp.Write(".gitignore", rules);
        var f = GitIgnoreSupport.Filter(gi);
        Assert.NotNull(f);
        return (tmp, f!);
    }

    [Fact]
    public void NegationOverridesEarlierIgnore()
    {
        var (tmp, f) = Setup("*.log\n!keep.log\n");
        using (tmp)
        {
            Assert.True(f("a.log", false));
            Assert.True(f("sub/b.log", false));
            Assert.False(f("keep.log", false));
            Assert.False(f("sub/keep.log", false));
        }
    }

    [Fact]
    public void DirectoryRule_AppliesToDirectoryItself()
    {
        var (tmp, f) = Setup("build/\n");
        using (tmp)
        {
            Assert.True(f("build", true));
            Assert.False(f("build", false));   // 同名文件不受目录规则影响
        }
    }

    [Fact]
    public void AnchoredRule_OnlyMatchesAtRoot()
    {
        var (tmp, f) = Setup("/root.txt\n");
        using (tmp)
        {
            Assert.True(f("root.txt", false));
            Assert.False(f("sub/root.txt", false));
        }
    }

    [Fact]
    public void GlobStar_MatchesAnyDepth()
    {
        var (tmp, f) = Setup("**/tmp\n");
        using (tmp)
        {
            Assert.True(f("tmp", true));
            Assert.True(f("a/tmp", true));
            Assert.True(f("a/b/c/tmp", true));
        }
    }

    [Fact]
    public void FilterIsIdempotent_OnAFileSet()
    {
        var (tmp, f) = Setup("*.log\n!keep.log\nbuild/\n");
        using (tmp)
        {
            var all = new[] { ("a.log", false), ("keep.log", false), ("build", true), ("src/x.cs", false), ("src/y.log", false) };
            var once = all.Where(p => !f(p.Item1, p.Item2)).ToArray();
            var twice = once.Where(p => !f(p.Item1, p.Item2)).ToArray();
            Assert.Equal(once, twice);                       // 幂等：再过滤一次不变
            Assert.Equal(new[] { "keep.log", "src/x.cs" }, once.Select(p => p.Item1).ToArray());
        }
    }

    [Fact]
    public void MissingGitignore_MeansNoFiltering()
    {
        Assert.Null(GitIgnoreSupport.Filter(Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid().ToString("N") + ".gitignore")));
    }

    [Fact]
    public void CustomExcludeOption_IsGone()
    {
        // 排除规则只剩 gitignore：--exclude 现在由轮子（System.CommandLine）判为未知选项
        var inv = CliInvocation.Parse(new[] { "archive", "--exclude", "*.log" });
        Assert.NotEmpty(inv.Errors);

        var root = CliInvocation.BuildRoot();
        var archive = root.Subcommands.First(c => c.Name == "archive");
        var names = archive.Options.Select(o => o.Name).ToArray();
        Assert.DoesNotContain("--exclude", names);
        Assert.Contains("--gitignore", names);
    }
[Fact]
    public void ScanSource_CollectsTopmostIgnoredRoots()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "build"));
        Directory.CreateDirectory(Path.Combine(tmp.Path, "build", "deep"));
        File.WriteAllText(Path.Combine(tmp.Path, "a.log"), "x");
        File.WriteAllText(Path.Combine(tmp.Path, "keep.log"), "x");
        File.WriteAllText(Path.Combine(tmp.Path, "build", "deep", "out.txt"), "x");
        File.WriteAllText(Path.Combine(tmp.Path, "src.cs"), "x");
        var gi = tmp.Write(".gitignore", "*.log\n!keep.log\nbuild/\n");

        var scan = Engine.ScanSource(tmp.Path, GitIgnoreSupport.Filter(gi), 20, null, collect: true);
        Assert.Equal(new[] { "a.log", "build" }, scan.IgnoredRoots.ToArray());   // 只有最外层
        Assert.Equal(3, scan.Files);            // .gitignore 自己 + keep.log + src.cs（被忽略的 a.log/ build 不算）
        Assert.DoesNotContain("a.log", scan.Rels!);
    }
}
