using System.Collections.Generic;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// Planner 的决策是纯函数（只要给它扫好的 SourceScan + 一份基准），适合单测。
public class PlannerTests
{
    static Engine.SourceScan Scan(long files, long bytes, long bigBytes = 0, bool collect = false) => new()
    {
        Files = files,
        Bytes = bytes,
        BigBytes = bigBytes,
        Rels = collect ? new List<string>() : null,
    };

    static BenchData Bench(int cores = 8, Dictionary<int, double> tau = null) => new()
    {
        Cores = cores,
        Knee = 4,
        Tau = tau ?? new Dictionary<int, double> { [1] = 80, [4] = 30, [8] = 24 },
        SpawnTarMs = 20,
        SpawnZstdMs = 18,
    };

    [Fact]
    public void Single_Pack_AlwaysOneShard()
    {
        var p = Planner.Create(new SystemFileSystem(), Scan(20000, 200L << 20), 3, 0, Path.GetTempPath(), 16, Bench(), "single");
        Assert.Equal(1, p.ShardCount);
        Assert.Equal(1, p.Units);
    }

    [Fact]
    public void FewFiles_NeverShards()
    {
        // 文件太少并行没意义（旧护栏：< 500 一律单流）
        var p = Planner.Create(new SystemFileSystem(), Scan(300, 30L << 20), 3, 0, Path.GetTempPath(), 16, Bench(), "auto");
        Assert.Equal(1, p.ShardCount);
    }

    [Fact]
    public void BigFileDominated_ForcesSingleStream_WithReason()
    {
        // ≥8 MiB 的文件占了一半以上 → 流水只是多一次落盘+读回
        var p = Planner.Create(new SystemFileSystem(), Scan(2000, 1L << 30, bigBytes: (long)(0.9 * (1L << 30))), 3, 0, Path.GetTempPath(), 16, Bench(), "auto");
        Assert.Equal(1, p.ShardCount);
        Assert.Contains("大文件", p.Reason);
    }

    [Fact]
    public void ManySmallFiles_ChoosePipeline_AndUnitsCoverShards()
    {
        var p = Planner.Create(new SystemFileSystem(), Scan(20000, 40L << 20), 3, 0, Path.GetTempPath(), 16, Bench(), "auto");
        Assert.True(p.ShardCount >= 2, "应选流水（分片 ≥ 2）");
        Assert.True(p.Units >= p.ShardCount, "unit 数不能少于分片数");
        Assert.True(p.TauUs > 0);
        Assert.True(p.EstTarSec > 0);
    }

    [Fact]
    public void UnitCount_RespectsByteCap()
    {
        // 大字节树：unit 数至少能覆盖 256 MiB/片，避免一帧几十 GB
        var p = Planner.Create(new SystemFileSystem(), Scan(20000, 600L << 20), 1, 0, Path.GetTempPath(), 16, Bench(), "auto");
        Assert.True(p.Units >= 3, $"600 MiB 至少切 3 个 unit，实际 {p.Units}");
    }

    [Fact]
    public void AutoLevel_IncompressibleData_DropsTo1()
    {
        using var tmp = new TempDir();
        tmp.WriteRandom("blob.bin", 2 << 20);
        var p = Planner.Create(new SystemFileSystem(), Scan(100, 2L << 20), -1, 0, tmp.Path, 16, Bench(), "single");
        Assert.Equal(1, p.Level);
    }

    [Fact]
    public void AutoLevel_CompressibleAndEnoughTarWork_ReachesHighLevel()
    {
        // 可压数据 + tar 时间足够（预算 = 15% × 预计 tar 时长）才允许上高档
        using var tmp = new TempDir();
        tmp.WriteZeros("zeros.bin", 2 << 20);
        var scan = Scan(200000, 2L << 20);        // est = 200000 × 90 µs ≈ 18 s → 预算 ≈ 2.7 s
        var p = Planner.Create(new SystemFileSystem(), scan, -1, 0, tmp.Path, 16, Bench(), "single");
        Assert.Equal(9, p.Level);
    }

    [Fact]
    public void AutoLevel_CompressibleButLittleTarWork_StaysLow()
    {
        // 同样的数据，但文件很少 → 预算只有 50 ms，压不动高档（这是刻意的：别为了压缩率让归档变慢）
        using var tmp = new TempDir();
        tmp.WriteZeros("zeros.bin", 2 << 20);
        var p = Planner.Create(new SystemFileSystem(), Scan(100, 2L << 20), -1, 0, tmp.Path, 16, Bench(), "single");
        Assert.True(p.Level <= 3, $"预算太小时不该上高档，实际 {p.Level}");
    }
}
