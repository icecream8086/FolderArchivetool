using System.Collections.Generic;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// POSIX 实用工具语法（POSIX.1 §12.2）的行为：长/短选项、= 与空格、聚合开关、'--' 终止符，
/// 以及“未知选项 / 缺参数 / 给开关配值 必须报错”。
public class PosixArgsTests
{
    static PosixArgs.Result P(params string[] args)
    {
        var spec = CliOptionSpec.Build();
        return PosixArgs.Parse(args, spec.ByName, spec.Shorts);
    }

    [Fact]
    public void LongOption_TwoForms_AreEquivalent()
    {
        Assert.Equal("3", P("--level", "3").Values["level"]);
        Assert.Equal("3", P("--level=3").Values["level"]);
    }

    [Fact]
    public void ShortOption_ThreeForms_AreEquivalent()
    {
        Assert.Equal("3", P("-l", "3").Values["level"]);
        Assert.Equal("3", P("-l3").Values["level"]);
        Assert.Equal("archive", P("-c", "archive").Values["cli"]);
        Assert.Equal("archive", P("-carchive").Values["cli"]);
    }

    [Fact]
    public void ShortFlags_CanBeGrouped()
    {
        var r = P("-hV");
        Assert.Contains("help", r.Flags);
        Assert.Contains("version", r.Flags);
        Assert.Null(r.Error);
    }

    [Fact]
    public void DoubleDash_EndsOptionParsing()
    {
        var r = P("--src", "x", "--", "--not-an-option", "-y");
        Assert.Equal("x", r.Values["src"]);
        Assert.Equal(new[] { "--not-an-option", "-y" }, r.Operands.ToArray());
        Assert.Null(r.Error);
    }

    [Fact]
    public void NegativeNumber_IsTreatedAsOptionValue()
    {
        var r = P("--vol-mb", "-5");
        Assert.Equal("-5", r.Values["vol-mb"]);
        Assert.Empty(r.Flags);
    }

    [Fact]
    public void UnknownOption_IsAnError()
    {
        Assert.Contains("unknown option", P("--nope").Error);
        Assert.Contains("unknown option", P("-Z").Error);
    }

    [Fact]
    public void MissingValue_IsAnError()
    {
        Assert.Contains("requires a value", P("--src").Error);
        Assert.Contains("requires a value", P("-l").Error);
    }

    [Fact]
    public void ValueOnFlag_IsAnError()
    {
        Assert.Contains("takes no value", P("--full=1").Error);
    }

    [Fact]
    public void OperandMode_StillWorks()
    {
        var r = P("benchmark", "--src", "x");
        Assert.Equal("x", r.Values["src"]);
        Assert.Equal(new[] { "benchmark" }, r.Operands.ToArray());
    }

    [Fact]
    public void RealisticCommandLine_ParsesEveryOption()
    {
        var r = P("-c", "backup", "-s", "D:/data", "--key=archives/x.tar.zst", "-m", "multipart",
                  "-p", "32", "-u", "8", "--manifest", "--manifest-format", "json", "--full");
        Assert.Null(r.Error);
        Assert.Equal("backup", r.Values["cli"]);
        Assert.Equal("D:/data", r.Values["src"]);
        Assert.Equal("archives/x.tar.zst", r.Values["key"]);
        Assert.Equal("multipart", r.Values["mode"]);
        Assert.Equal("32", r.Values["part-mb"]);
        Assert.Equal("8", r.Values["up-threads"]);
        Assert.Equal("json", r.Values["manifest-format"]);
        Assert.Contains("manifest", r.Flags);
        Assert.Contains("full", r.Flags);
    }
}
