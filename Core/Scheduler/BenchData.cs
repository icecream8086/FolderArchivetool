using System;
using System.Collections.Generic;
using System.Linq;

namespace FolderArchiver;

public sealed class LaneStat
{
    public double StreamMbS;   // 单条 zstd -T<cores> 的吞吐（单流模式）
    public double LaneMbS;     // 一条 -T2 车道的吞吐（车道模式）
    public double Ratio;       // 输出/输入
}

/// 机器基准 + 自学习：源卷能提供什么（每文件 open 成本、并发膝点、带宽、进程启动、压缩吞吐）
public sealed class BenchData
{
    public string Fingerprint = "";
    public string MeasuredAt = "";
    public int TtlDays = 30;
    public int Cores;
    public int Knee;
    public Dictionary<int, double> Tau = new();        // 合成探针：k 条车道时每文件 µs
    public double RSeqMbS;
    public double SpawnTarMs = 16.7;
    public double SpawnZstdMs = 9.6;
    public Dictionary<int, LaneStat> Zstd = new();     // level → 能力

    public string Error = "";                          // 探针失败原因（非空 = 这份基准不可用，别写盘）

    public int Runs;                                   // 自学习样本数
    public Dictionary<int, double> TauEff = new();     // 真实作业按分片数分桶的端到端 µs/文件（EMA）
    public int LastLevel, LastShards;

    /// 没有 src 指纹也能判断「这份基准还能用吗」：有测量时间、没过期、且确实有数据
    public bool Usable() =>
        Error.Length == 0 && MeasuredAt.Length > 0 &&
        // 用 InvariantCulture 解析：bench.toml 可能是在别的区域/历法（如 th-TH 佛历、ar-SA 回历）写下的，
        // 用当前区域解析会得到错年份 → 基准被误判成“过期”
        DateTime.TryParse(MeasuredAt, System.Globalization.CultureInfo.InvariantCulture,
                          System.Globalization.DateTimeStyles.RoundtripKind, out var dt) &&
        (DateTime.Now - dt).TotalDays <= Math.Max(1, TtlDays) &&
        (Tau.Count > 0 || Zstd.Count > 0 || TauEff.Count > 0);

    /// 优先级：真实作业学到的 → 合成探针 → 保守默认
    public double EffTau(int k, double fallback = 90)
    {
        if (TauEff.TryGetValue(k, out var e) && e > 0) return e;
        if (Tau.TryGetValue(k, out var p) && p > 0) return p;
        return fallback;
    }

    /// 选车道数：最小化「总时长 = 文件数 × 每文件成本 + 帧数 × 进程固定成本」
    /// 数据太少时帧成本占比高会自然压回 1~2 条车道，这比按 CPU 数或阈值找膝点稳
    public int BestK(long files, int cap, double frameCostMs, int fallback = 4)
    {
        if (cap < 2) return 1;
        // 口径不同不能混比：学到的（端到端，含管道/压缩）至少要有两个分片数的样本才用，
        // 只有 1 个桶时不能拿它锁死车道数（只跑过一次单流 → 之后永远单流，这是之前的一个陷阱）
        Dictionary<int, double> src;
        if (TauEff.Count >= 2) src = TauEff;
        else if (Tau.Count > 0) src = Tau;
        else src = new Dictionary<int, double>();
        if (src.Count == 0) return Math.Min(fallback, cap);
        int bestK = 1; double best = double.MaxValue;
        foreach (var kv in src.OrderBy(x => x.Key))
        {
            int k = kv.Key;
            if (k > cap || kv.Value <= 0) continue;
            double cost = files * kv.Value / 1e6 + k * frameCostMs / 1000.0;
            if (cost < best) { best = cost; bestK = k; }
        }
        return bestK;
    }

    public double RateMbS(int level, bool single, Dictionary<int, LaneStat> dflt)
    {
        var table = Zstd.Count > 0 ? Zstd : dflt;
        var s = BenchData.Estimate(level, table);
        double v = single ? s.StreamMbS : s.LaneMbS;
        return v > 0 ? v : (single ? 60 : 20);
    }

    /// 没有基准文件时的保守默认：只留实测过的三档（1 / 3 / 9），其余按幂律估
    /// 依据：zstd 吞吐随级别大致按 (9/L)^3.5 衰减（实测 L15 ≈ 4.6 MB/s、L19 ≈ 1.2 MB/s 能对上）
    public static Dictionary<int, LaneStat> Defaults() => new()
    {
        [1] = new LaneStat { StreamMbS = 400, LaneMbS = 200, Ratio = 1.0 },
        [3] = new LaneStat { StreamMbS = 167, LaneMbS = 55, Ratio = 0.22 },
        [9] = new LaneStat { StreamMbS = 30, LaneMbS = 55, Ratio = 0.20 },
    };

    /// 表里没有的级别按幂律从 9 档推出来（只用于决策排序，不参与计费）
    public static LaneStat Estimate(int level, Dictionary<int, LaneStat> table)
    {
        if (table.TryGetValue(level, out var hit)) return hit;
        var r9 = table.TryGetValue(9, out var nine) ? nine : new LaneStat { StreamMbS = 30, LaneMbS = 55, Ratio = 0.2 };
        double k = Math.Pow(9.0 / Math.Max(1, level), 3.5);
        return new LaneStat
        {
            StreamMbS = Math.Max(0.2, Math.Round(r9.StreamMbS * k, 1)),
            LaneMbS = Math.Max(0.5, Math.Round(r9.LaneMbS * k, 1)),
            Ratio = r9.Ratio,
        };
    }
}
