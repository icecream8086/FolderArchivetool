using System.Collections.Generic;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

public class BenchTests
{
    static Dictionary<int, LaneStat> Table() => new()
    {
        [1] = new LaneStat { StreamMbS = 400, LaneMbS = 200, Ratio = 1.0 },
        [3] = new LaneStat { StreamMbS = 167, LaneMbS = 55, Ratio = 0.22 },
        [9] = new LaneStat { StreamMbS = 30, LaneMbS = 55, Ratio = 0.20 },
    };

    [Theory]
    [InlineData("C:|NTFS|cpu:12", "C:|NTFS")]
    [InlineData("D:|NTFS|cpu:8", "D:|NTFS")]
    [InlineData("unc:nas|NTFS|cpu:12", "unc:nas|NTFS")]
    [InlineData("", "")]
    [InlineData("weird", "weird")]
    public void VolumeKey_SplitsOffCpu(string fingerprint, string expected)
        => Assert.Equal(expected, Bench.VolumeKey(fingerprint));

    [Fact]
    public void Estimate_KnownLevelPassesThrough()
    {
        var t = Table();
        Assert.Same(t[9], BenchData.Estimate(9, t));
        Assert.Same(t[3], BenchData.Estimate(3, t));
    }

    [Fact]
    public void Estimate_UnknownLevelFallsOffByPowerLaw()
    {
        var t = Table();
        var l15 = BenchData.Estimate(15, t);
        var l19 = BenchData.Estimate(19, t);
        Assert.True(l15.StreamMbS < t[9].StreamMbS, "15 档应比 9 档慢");
        Assert.True(l19.StreamMbS < l15.StreamMbS, "19 档应比 15 档更慢");
        Assert.True(l19.StreamMbS > 0.1, "不能算出 0");
    }

    [Fact]
    public void Defaults_HasOnlyMeasuredLevels()
    {
        var d = BenchData.Defaults();
        Assert.Equal(new[] { 1, 3, 9 }, new List<int>(d.Keys).ToArray());
    }

    [Fact]
    public void BestK_NoSamples_UsesFallback()
    {
        var b = new BenchData { SpawnTarMs = 20 };
        Assert.Equal(4, b.BestK(20000, 16, 20, 4));
    }

    [Fact]
    public void BestK_SingleLearnedBucket_DoesNotLockToThatK()
    {
        // 只有 1 个自学习桶时不能采信（跑过一次单流就永远单流，是历史陷阱）
        var b = new BenchData { SpawnTarMs = 20 };
        b.TauEff[1] = 120;
        Assert.NotEqual(1, b.BestK(20000, 16, 20, 4));
    }

    [Fact]
    public void BestK_TwoBuckets_PicksCheaper()
    {
        var b = new BenchData { SpawnTarMs = 20 };
        b.TauEff[1] = 120;
        b.TauEff[4] = 40;
        Assert.Equal(4, b.BestK(20000, 16, 20, 1));
    }

    [Fact]
    public void BestK_FrameCostPanalizesManyLanes()
    {
        var b = new BenchData();
        b.TauEff[1] = 40;
        b.TauEff[8] = 39;      // 8 车道几乎不更快
        Assert.Equal(1, b.BestK(300, 16, frameCostMs: 200));   // 帧成本高 → 少切
    }

    [Fact]
    public void BestK_CapOfOne_ReturnsOne()
    {
        var b = new BenchData();
        b.TauEff[1] = 10;
        b.TauEff[4] = 10;
        Assert.Equal(1, b.BestK(1000, 1, 20, 4));
    }

    [Fact]
    public void Usable_RequiresMeasuredAtAndTable()
    {
        // 空壳：没有测过、也没有任何表 → 不可用
        Assert.False(new BenchData().Usable());

        // 有表格但没测过时间戳 → 依然不可用（防止手写 toml 冒充基准）
        var noTs = new BenchData { Cores = 8 };
        noTs.Tau[1] = 50;
        Assert.False(noTs.Usable());

        // 探针失败过的 → 不可用
        var failed = new BenchData { MeasuredAt = DateTime.Now.ToString("s") };
        failed.Tau[1] = 50;
        failed.Error = "probe failed";
        Assert.False(failed.Usable());

        // 测过且未过期 → 可用
        var ok = new BenchData { MeasuredAt = DateTime.Now.ToString("s"), Cores = 8, Knee = 4 };
        ok.Tau[1] = 50;
        Assert.True(ok.Usable());

        // 过期（超过 ttl_days）→ 不可用
        var old = new BenchData { MeasuredAt = DateTime.Now.AddDays(-400).ToString("s"), TtlDays = 30 };
        old.Tau[1] = 50;
        Assert.False(old.Usable());
    }
}
