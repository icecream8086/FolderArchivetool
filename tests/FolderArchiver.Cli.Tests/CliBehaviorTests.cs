using System;
using System.Globalization;
using System.Threading;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 这几条都是“实际跑 CLI 才暴露”的问题：
/// 1) 非法数值被静默吃掉（--vol-mb abc 变成“不分卷”）
/// 2) 只认 args[0]=="--cli"，于是 `-c archive` 直接弹 GUI 窗口
/// 3) bench.toml 的 measured_at 用当前区域解析，跨历法机器会把基准判成过期
public class CliBehaviorTests
{
    [Theory]
    [InlineData("5", false)]
    [InlineData("-5", false)]
    [InlineData("99999999999", true)]   // 超出 int 范围：以前会被当成“没给”
    [InlineData("abc", true)]
    [InlineData("1.5", true)]
    [InlineData("", false)]              // 没给 = 合法（用默认）
    [InlineData(null, false)]
    public void NumberArgError_FlagsBadValues(string raw, bool expectError)
        => Assert.Equal(expectError, Cli.NumberArgError("vol-mb", raw) != null);

    [Fact]
    public void Bench_MeasuredAt_ParsesRegardlessOfCurrentCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            // th-TH 用佛历：用当前区域解析 "2026-..." 会得到差 543 年的年份 → 基准被判过期
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            var d = new BenchData { MeasuredAt = "2026-12-11T16:00:00", Cores = 8, Knee = 4, TtlDays = 30 };
            d.Tau[1] = 80;
            Assert.True(d.Usable(), "跨历法（th-TH）时基准不应被判过期");
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void ExitCode_MapsCancelledAndFailureOnce()
    {
        Assert.Equal(0, Cli.ExitCodeFor(new JobResult { Ok = true }));
        Assert.Equal(1, Cli.ExitCodeFor(new JobResult { Ok = false, Failure = new JobError(JobErrorKind.ExtractTool, "x") }));
        Assert.Equal(1, Cli.ExitCodeFor(new JobResult { Ok = false }));
        Assert.Equal(130, Cli.ExitCodeFor(new JobResult { Ok = false, Failure = new JobError(JobErrorKind.Cancelled, "c") }));
    }
}
