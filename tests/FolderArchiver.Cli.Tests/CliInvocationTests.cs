using System.Linq;
using System.Text;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 命令行解析交给 System.CommandLine（轮子）。这里钉住：
/// 长/短选项、短选项紧贴值、旧的 --cli 写法兼容、未知选项报错、help 由轮子提供。
public class CliInvocationTests
{
    [Fact]
    public void LongAndShortOptions_AreEquivalent()
    {
        var a = CliInvocation.Parse(new[] { "archive", "--level", "3", "--src", "D:/x" });
        var b = CliInvocation.Parse(new[] { "archive", "-l", "3", "-s", "D:/x" });
        Assert.Empty(a.Errors);
        Assert.Empty(b.Errors);
        Assert.Equal("archive", a.Mode);
        Assert.Equal("3", a.Values["level"]);
        Assert.Equal("3", b.Values["level"]);
        Assert.Equal("D:/x", b.Values["src"]);
    }

    [Fact]
    public void ShortOptionValueForms_AreHandledByTheWheel()
    {
        // -l 3 / --level=3 是标准写法
        Assert.Equal("3", CliInvocation.Parse(new[] { "archive", "-l", "3" }).Values["level"]);
        Assert.Equal("3", CliInvocation.Parse(new[] { "archive", "--level=3" }).Values["level"]);

        // 紧贴写法 -l3 由轮子自己决定（默认接受），我们不额外做转换
        var attached = CliInvocation.Parse(new[] { "archive", "-l3" });
        Assert.Equal("3", attached.Values["level"]);
    }

    [Fact]
    public void UnknownOption_IsRejectedByTheWheel()
    {
        var inv = CliInvocation.Parse(new[] { "archive", "--exclude", "*.log" });
        Assert.NotEmpty(inv.Errors);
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
    public void FlagsAreReported()
    {
        var inv = CliInvocation.Parse(new[] { "archive", "--manifest", "--full" });
        Assert.Empty(inv.Errors);
        Assert.Contains("manifest", inv.Flags);
        Assert.Contains("full", inv.Flags);
    }

    [Fact]
    public void HelpIsProvidedAndListsOptions()
    {
        var root = CliInvocation.BuildRoot();
        var archive = root.Subcommands.First(c => c.Name == "archive");
        var names = archive.Options.Select(o => o.Name).ToArray();
        Assert.Contains("--src", names);
        Assert.Contains("--level", names);
        Assert.Contains("--vol-mb", names);
        // help 由轮子注入（不列在静态 Options 上），这里用行为验证
        Assert.True(CliInvocation.Parse(new[] { "archive", "--help" }).HelpRequested);
    }

    [Fact]
    public void EveryMode_HasAtLeastOneOption()
    {
        var root = CliInvocation.BuildRoot();
        foreach (var name in CliInvocation.Modes)
        {
            var cmd = root.Subcommands.First(c => c.Name == name);
            Assert.True(cmd.Options.Count > 0, name + " 没有选项");
        }
    }
}
