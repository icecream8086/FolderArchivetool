using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Tomlyn;
using Tomlyn.Model;

namespace FolderArchiver;

/// 单个压缩级别的实测能力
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
        DateTime.TryParse(MeasuredAt, out var dt) &&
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

public static partial class Bench
{
    public static string FilePath => Settings.BenchPath();

    /// 当前目录里有可用的机器基准（GUI 启动时据此把「tar 调度方式」默认成自动）
    /// 有没有任何一份可用基准（不看卷）
    public static bool Usable() => LoadFile().Vols.Values.Any(v => v.Usable());

    /// 现有基准是否覆盖这个源目录所在的卷（按卷取档 + 指纹校验：卷/文件系统/核数一致才算）
    public static bool CoversSource(string srcDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(srcDir)) return true;      // 还没选源，先不唠叨
            var d = LoadFor(srcDir);
            return d.Usable() && string.Equals(d.Fingerprint, Fingerprint(srcDir), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // ---------------- 读 / 写（按卷分档，一台机多个盘各一份）----------------
    /// 卷键：砍掉 `|cpu:` 段后的指纹（"C:|NTFS|cpu:12" → "C:|NTFS"；UNC → "unc:host|NTFS"）。
    /// 同一个盘换核数不该换档，所以核数不进键。
    public static string VolumeKey(string fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint)) return "";
        int cut = fingerprint.IndexOf("|cpu:", StringComparison.OrdinalIgnoreCase);
        return cut > 0 ? fingerprint[..cut] : fingerprint;
    }


    /// 读整份文件（生产路径）
    static (Dictionary<string, BenchData> Vols, BenchData Machine) LoadFile() => LoadFileFrom(FilePath);

    /// 从指定文件读整份（单测用）：机器级参数 + 每个卷一份测量档
    public static (Dictionary<string, BenchData> Vols, BenchData Machine) LoadFileFrom(string benchPath)
    {
        var vols = new Dictionary<string, BenchData>(StringComparer.OrdinalIgnoreCase);
        var m = new BenchData();
        try
        {
            if (!File.Exists(benchPath)) return (vols, m);
            var root = TomlSerializer.Deserialize<TomlTable>(File.ReadAllText(benchPath));
            if (root == null) return (vols, m);
            TomlTable? T(TomlTable? t, string k) => t != null && t.TryGetValue(k, out var v) && v is TomlTable tt ? tt : null;

            void ReadMachine(BenchData d, TomlTable? b)
            {
                d.Cores = I(b, "cores");
                d.TtlDays = I(b, "ttl_days", 30);
                d.SpawnTarMs = D(b, "spawn_tar_ms", d.SpawnTarMs);
                d.SpawnZstdMs = D(b, "spawn_zstd_ms", d.SpawnZstdMs);
            }
            void ReadZstd(BenchData d, TomlTable? z)
            {
                if (z == null) return;
                foreach (var lv in new[] { 1, 3, 9, 12, 15, 19 })
                {
                    var st = new LaneStat
                    {
                        StreamMbS = D(z, "lvl" + lv + "_stream_mb_s"),
                        LaneMbS = D(z, "lvl" + lv + "_lane_mb_s"),
                        Ratio = D(z, "lvl" + lv + "_ratio"),
                    };
                    if (st.StreamMbS > 0 || st.LaneMbS > 0) d.Zstd[lv] = st;
                }
            }
            void ReadVolume(BenchData d, TomlTable? b, TomlTable? s, TomlTable? l)
            {
                d.Fingerprint = S(b, "fingerprint");
                d.MeasuredAt = S(b, "measured_at");
                d.Knee = I(b, "knee");
                d.RSeqMbS = D(s, "r_seq_mb_s");
                if (s != null)
                    foreach (var k in new[] { 1, 2, 4, 8, 12, 16 })
                    {
                        var v = D(s, "tau_k" + k + "_us");
                        if (v > 0) d.Tau[k] = v;
                    }
                if (l != null)
                {
                    d.Runs = I(l, "runs");
                    d.LastLevel = I(l, "last_level");
                    d.LastShards = I(l, "last_shards");
                    foreach (var k in new[] { 1, 2, 4, 8, 12, 16 })
                    {
                        var v = D(l, "tau_k" + k + "_us");
                        if (v > 0) d.TauEff[k] = v;
                    }
                }
            }

            var bRoot = T(root, "bench");
            ReadMachine(m, bRoot);
            ReadZstd(m, T(root, "zstd") ?? T(bRoot, "zstd"));

            // 新格式：[bench.volumes."C:"] …
            var volTable = T(bRoot, "volumes") ?? T(root, "volumes");
            if (volTable != null)
            {
                foreach (var kv in volTable)
                {
                    if (kv.Value is not TomlTable vt) continue;
                    var d = new BenchData();
                    ReadVolume(d, vt, T(vt, "source"), T(vt, "learned"));
                    vols[kv.Key] = d;
                }
            }
            else if (bRoot != null && S(bRoot, "fingerprint").Length > 0)
            {
                // 旧格式（单卷平铺）：当成一个卷读进来，下次保存会自动升级
                var d = new BenchData();
                ReadVolume(d, bRoot, T(root, "source"), T(root, "learned"));
                var key = VolumeKey(d.Fingerprint);
                if (key.Length > 0) vols[key] = d;
            }
        }
        catch { }
        return (vols, m);
    }

    /// 所有档里最能用的那份（给“有没有基准”这类判断题用）
    public static BenchData Load() => LoadFileFrom(FilePath).Machine;

    /// 按源目录取它所在卷的档：机器级参数（核数/启动成本/压缩能力）合并进来，
    /// 这样 Planner 拿到的还是同一个 BenchData 形状，不用改签名。
    public static BenchData LoadFor(string srcDir) => LoadFor(srcDir, FilePath);

    /// 指定 bench 文件取卷档（单测用）
    public static BenchData LoadFor(string srcDir, string benchPath)
    {
        var (vols, m) = LoadFileFrom(benchPath);
        var fp = Fingerprint(srcDir);
        var key = VolumeKey(fp);
        BenchData? d = null;
        if (key.Length > 0 && vols.TryGetValue(key, out var hit)) d = hit;
        if (d == null) return m;                     // 这个卷没测过：只有机器级参数
        d.Cores = m.Cores;
        d.TtlDays = m.TtlDays;
        d.SpawnTarMs = m.SpawnTarMs;
        d.SpawnZstdMs = m.SpawnZstdMs;
        foreach (var kv in m.Zstd) d.Zstd[kv.Key] = kv.Value;
        if (!string.Equals(d.Fingerprint, fp, StringComparison.OrdinalIgnoreCase)) d.MeasuredAt = "";  // 核数变了 → 视为过期
        return d;
    }

    /// 写回：保留其它卷的档，只更新这份 d 对应的卷
    public static void Save(BenchData d) => Save(d, FilePath);

    /// 写回指定 bench 文件（单测用）
    public static void Save(BenchData d, string benchPath)
    {
        try
        {
            var (vols, machine) = LoadFileFrom(benchPath);
            var key = VolumeKey(d.Fingerprint);
            if (key.Length == 0) key = "C:";         // 极端兜底：没有指纹时也不丢数据
            vols[key] = d;
            if (machine.Cores == 0) machine.Cores = d.Cores;

            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string F(double v) => v.ToString("0.###", inv);
            string Q(string s) => "\"" + s.Replace("\\", "/") + "\"";
            var sb = new StringBuilder();
            sb.AppendLine("# bench.toml — 机器基准（FolderArchiver 生成；删掉这个文件就回退到内置默认值）");
            sb.AppendLine("# 一台机可以有多份「卷」档案：[bench.volumes.\"C:\"] / \"D:\" / \"unc:host\" …");
            sb.AppendLine("# 调度器按「源所在的卷」挑对应那份；[learned] 每次作业结束自动回写。");
            sb.AppendLine();
            sb.AppendLine("[bench]");
            sb.AppendLine("cores = " + Math.Max(machine.Cores, d.Cores));
            sb.AppendLine("ttl_days = " + Math.Max(machine.TtlDays, d.TtlDays));
            sb.AppendLine("spawn_tar_ms = " + F(d.SpawnTarMs > 0 ? d.SpawnTarMs : machine.SpawnTarMs));
            sb.AppendLine("spawn_zstd_ms = " + F(d.SpawnZstdMs > 0 ? d.SpawnZstdMs : machine.SpawnZstdMs));
            sb.AppendLine();
            var zstdTable = d.Zstd.Count > 0 ? d.Zstd : machine.Zstd;
            if (zstdTable.Count > 0)
            {
                sb.AppendLine("[bench.zstd]");
                foreach (var kv in zstdTable.OrderBy(x => x.Key))
                {
                    var st = kv.Value;
                    sb.AppendLine("lvl" + kv.Key + "_stream_mb_s = " + F(st.StreamMbS));
                    sb.AppendLine("lvl" + kv.Key + "_lane_mb_s = " + F(st.LaneMbS));
                    sb.AppendLine("lvl" + kv.Key + "_ratio = " + F(st.Ratio));
                }
                sb.AppendLine();
            }

            foreach (var kv in vols.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var v = kv.Value;
                sb.AppendLine("[bench.volumes." + Q(kv.Key) + "]");
                sb.AppendLine("fingerprint = " + Q(v.Fingerprint));
                sb.AppendLine("measured_at = \"" + v.MeasuredAt + "\"");
                sb.AppendLine("knee = " + v.Knee);
                sb.AppendLine();
                sb.AppendLine("[bench.volumes." + Q(kv.Key) + ".source]");
                foreach (var t in v.Tau.OrderBy(x => x.Key)) sb.AppendLine("tau_k" + t.Key + "_us = " + F(t.Value));
                sb.AppendLine("r_seq_mb_s = " + F(v.RSeqMbS));
                sb.AppendLine();
                sb.AppendLine("[bench.volumes." + Q(kv.Key) + ".learned]");
                sb.AppendLine("# k = 分片数，值是端到端每文件耗时（EMA）");
                sb.AppendLine("runs = " + v.Runs);
                sb.AppendLine("last_level = " + v.LastLevel);
                sb.AppendLine("last_shards = " + v.LastShards);
                foreach (var t in v.TauEff.OrderBy(x => x.Key)) sb.AppendLine("tau_k" + t.Key + "_us = " + F(t.Value));
                sb.AppendLine();
            }

            var dir = Path.GetDirectoryName(benchPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(benchPath, sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    public static string Fingerprint(string dir)
    {
        string vol = "?";
        try
        {
            var full = Path.GetFullPath(dir);
            if (full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                vol = "unc:" + full.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            }
            else
            {
                var root2 = Path.GetPathRoot(full) ?? "C:\\";
                var di = new DriveInfo(root2);
                vol = di.Name.TrimEnd('\\') + "|" + di.DriveFormat;
            }
        }
        catch { }
        return vol + "|cpu:" + Environment.ProcessorCount;
    }

    // ---------------- 自学习回写 ----------------
    public static void Learn(int files, long bytes, double seconds, int shards, int level, string srcDir = null)
    {
        try
        {
            // 小作业里固定开销（进程启动、扫描、管道）占比太大，学到的数会污染模型
            if (files < 2000 || seconds < 1.5) return;
            var d = srcDir != null ? LoadFor(srcDir) : Load();
            if (d.Fingerprint.Length == 0 && srcDir != null) d.Fingerprint = Fingerprint(srcDir);
            double us = seconds * 1e6 / files;
            int k = Math.Max(1, shards);
            // 归到最近的桶，样本少时按 0.4 权重并入
            var bucket = new[] { 1, 2, 4, 8, 12, 16 }.OrderBy(x => Math.Abs(x - k)).First();
            d.TauEff[bucket] = d.TauEff.TryGetValue(bucket, out var old)
                ? (d.Runs < 5 ? (old + us) / 2 : old * 0.7 + us * 0.3)
                : us;
            d.Runs++;
            d.LastLevel = level;
            d.LastShards = shards;
            if (d.Cores == 0) d.Cores = Environment.ProcessorCount;
            Save(d);
        }
        catch { }
    }

    // ---------------- 进程小工具 ----------------
    static double MinRunMs(string exe, string[] args, int reps)
    {
        double best = double.MaxValue;
        for (int i = 0; i < reps; i++)
        {
            var (rc, outv, _) = RunProc(exe, args, 20000);
            if (rc == 0 || outv.ms > 0) best = Math.Min(best, outv.ms);
        }
        return best == double.MaxValue ? 20 : Math.Round(best, 1);
    }

    static (int rc, (double ms, long len) outv, string err) RunProc(string exe, string[] args, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            long len = 0;
            var buf = new byte[256 * 1024];
            var drain = new Thread(() =>
            {
                try
                {
                    int n;
                    while ((n = p.StandardOutput.BaseStream.Read(buf, 0, buf.Length)) > 0) len += n;
                }
                catch { }
            }) { IsBackground = true };
            drain.Start();
            string err = "";
            var errT = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } }
            try { err = errT.Result; } catch { }
            drain.Join(5000);
            sw.Stop();
            return (p.HasExited ? p.ExitCode : -1, (sw.Elapsed.TotalMilliseconds, len), err ?? "");
        }
        catch (Exception e)
        {
            sw.Stop();
            return (-1, (sw.Elapsed.TotalMilliseconds, 0), e.Message);
        }
    }

    // toml 取值小工具
    static string S(TomlTable? t, string k, string dflt = "") => t != null && t.TryGetValue(k, out var v) && v != null ? v.ToString() ?? dflt : dflt;
    static int I(TomlTable t, string k, int dflt = 0) => t != null && t.TryGetValue(k, out var v) && v != null && int.TryParse(v.ToString(), out var r) ? r : dflt;
    static double D(TomlTable t, string k, double dflt = 0) =>
        t != null && t.TryGetValue(k, out var v) && v != null &&
        double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : dflt;
}
