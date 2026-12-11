using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace FolderArchiver;

/// 按「这台机器实测能提供什么」+「这棵树长什么样」做调度决策
/// 目标：不让压缩侧饿（分片数与级别都要服从速率匹配），也不为噪声付进程启动成本
public static class Planner
{
    public sealed class Plan
    {
        public int Level = 3;            // 实际使用的 zstd 级别
        public int Threads = 0;          // 0 = 全部核心
        public int ShardCount = 1;       // tar 车道数
        public int Units = 1;            // 细粒度 unit 数（一帧 = 一个 unit）
        public int K = 1;                // 选中的车道数（未受 pack 限制时）
        public double TauUs = 90;        // 每文件有效耗时
        public double EstTarSec;         // 预计 tar 阶段时长
        public double SampleRatio = 1;   // 抽样可压缩比（1 = 完全不可压缩）
        public string Reason = "";
    }

    /// level < 0 表示“自动”；bench 里的数字来自 bench.toml / 自学习，缺省则用保守默认
    public static Plan Create(Engine.SourceScan scan, int level, int threads, string srcDir, int cap = 0, BenchData? bench = null, string pack = "single")
    {
        bench ??= new BenchData();
        int limit = cap > 0 ? cap : Environment.ProcessorCount;
        var p = new Plan { Level = level >= 0 ? level : 3, Threads = threads };
        double avg = scan.Files > 0 ? (double)scan.Bytes / scan.Files : 0;

        // 车道数：最小化「总时长 = 文件数 × 每文件成本 + 帧数 × 进程固定成本」
        // 数据量小时帧成本会把车道数自然压回 1~2，数据量大了才放开
        // 车道流水里压缩与 tar 重叠，zstd 进程启动不在关键路径上，只算 tar 启动成本
        double frameCostMs = bench.SpawnTarMs;
        p.K = bench.BestK(scan.Files, limit, frameCostMs, 4);
        p.TauUs = bench.EffTau(p.K, 90);

        // 预计 tar 时长：tau 已是在 K 条车道下的每文件墙钟成本，总量 = 文件数 × tau
        p.EstTarSec = scan.Files * p.TauUs / 1e6;
        if (avg > (4 << 20) && bench.RSeqMbS > 0)
            p.EstTarSec = Math.Max(p.EstTarSec, scan.Bytes / (bench.RSeqMbS * 1048576.0));

        // 分片数就取目标函数的最优解（帧成本已计入），不再用「平均大小/文件数」这类魔数
        p.ShardCount = pack?.ToLowerInvariant() switch
        {
            "fair" => Math.Clamp(limit, 2, 16),
            "auto" => Math.Clamp(p.K, 1, 16),
            _ => 1,
        };
        if (scan.Files < 500) p.ShardCount = 1;      // 文件太少并行没意义（保留旧护栏）

        // 数据主要在大文件里时并行没收益：tar 已是带宽瓶颈，流水反而多一次「落盘 + 读回」。
        // 只在「自动」时这么做：用户显式选 fair（强制分片）就是他要的，别替他改。
        bool bigDominated = scan.BigBytes > scan.Bytes / 2;
        if (bigDominated && p.ShardCount > 1 && string.Equals(pack, "auto", StringComparison.OrdinalIgnoreCase))
        {
            p.ShardCount = 1;
            p.Reason = (p.Reason.Length > 0 ? p.Reason + " · " : "")
                     + I18n.T("e.planBigSingle", Fmt.Human(scan.BigBytes), Fmt.Human(scan.Bytes));
        }

        // unit 粒度同时受「时间」和「字节」约束：
        //   时间：一帧 ≈ 150 ms 的 tar 工作 → 首帧很快出现，压缩车道立刻有活
        //   字节：一帧 ≤ 256 MiB → 临时 tar 不会把缓存盘顶爆，进度也才动得起来
        // （151 GiB 的树如果只切 64 片，每片 2.4 GB，几十分钟没反馈、缓存也会被吃满）
        const double targetUnitSec = 0.15;
        const long unitByteCap = 256L << 20;
        int unitsByTime = p.EstTarSec <= 0 ? 1 : (int)Math.Round(p.EstTarSec / targetUnitSec);
        int unitsByBytes = (int)Math.Min(4096, Math.Max(1, (scan.Bytes + unitByteCap - 1) / unitByteCap));
        int units = Math.Max(Math.Max(unitsByTime, unitsByBytes), p.ShardCount);
        p.Units = p.ShardCount <= 1 ? 1 : Math.Clamp(units, Math.Max(2, p.ShardCount), 4096);

        if (level < 0)
        {
            // 自动级别：抽样估压缩率
            p.SampleRatio = EstimateRatio(srcDir, 4 << 20);
            int cand = p.SampleRatio < 0.60 ? 9 : p.SampleRatio < 0.92 ? 3 : 1;

            // 级别决策：以「压缩时间不超过 tar 时间的 15%」为预算，取满足预算的最高档
            // 注意：当前压缩阶段是逐帧串行的，车道容量按 1 算；帧/车道流水落地后改成 1..4
            int compressLanes = p.ShardCount <= 1 ? 1 : Math.Clamp(Math.Min(4, p.Units), 1, 4);
            var table = BenchData.Defaults();
            double bytesMb = scan.Bytes / 1048576.0;
            double budget = Math.Max(0.05, 0.15 * p.EstTarSec);
            int best = 1;
            foreach (var cand2 in new[] { 19, 15, 12, 9, 3, 1 })
            {
                if (cand2 > cand) continue;                 // 不超过抽样认为值得的档次
                double rate = compressLanes * bench.RateMbS(cand2, true, table);
                double tz = rate > 0 ? bytesMb / rate : double.MaxValue;
                if (tz <= budget) { best = cand2; break; }
            }
            p.Level = best;
            p.Reason += (p.Reason.Length > 0 ? " · " : "") + I18n.T("e.planReasonBench", p.TauUs, p.EstTarSec, p.SampleRatio);
        }
        return p;
    }

    static double EstimateRatio(string dir, int sampleBytes)
    {
        try
        {
            var buf = new byte[sampleBytes];
            int got = 0;
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var f in Directory.EnumerateFiles(dir, "*", opt))
            {
                if (got >= sampleBytes) break;
                using var fs = File.OpenRead(f);
                int n = fs.Read(buf, got, sampleBytes - got);
                got += n;
            }
            if (got == 0) return 1;

            using var ms = new MemoryStream();
            using (var z = new DeflateStream(ms, CompressionLevel.Fastest, true)) z.Write(buf, 0, got);
            return ms.Length / (double)got;
        }
        catch { return 1; }
    }
}
