using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace FolderArchiver;

public static partial class Bench
{
    // ---------------- 探针 ----------------
    /// 轻量探针：读源树里真实存在的文件，测 k 条车道的每文件成本；full=true 时再测顺序读与 zstd 各档
    public static BenchData Probe(string srcDir, bool full, Action<string> log = null)
    {
        var d = new BenchData
        {
            Fingerprint = Fingerprint(srcDir),
            MeasuredAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            Cores = Environment.ProcessorCount,
        };
        var files = SampleFiles(srcDir, 2048, 8L << 20);
        MinRunMs(ToolLocator.Tar(), new[] { "--version" }, 1);     // 预热（首次冷启动虚高）
        MinRunMs(ToolLocator.Zstd(), new[] { "--version" }, 1);
        d.SpawnTarMs = MinRunMs(ToolLocator.Tar(), new[] { "--version" }, 3);
        d.SpawnZstdMs = MinRunMs(ToolLocator.Zstd(), new[] { "--version" }, 3);

        long sampleBytes = 0;
        foreach (var f in files) sampleBytes += Math.Min(f.len, 4L << 20);
        log?.Invoke(I18n.T("bench.stepSample", files.Count, Fmt.Human(sampleBytes)));

        if (files.Count < 8)
        {
            // 探针读完不出的原因必须说清楚：空文件夹 / 只有空文件 / 全都读不了
            d.Error = I18n.T("bench.noFiles", files.Count, srcDir);
            return d;    // 由调用方决定怎么说（CLI 打印 / GUI 弹框），避免同一句话出现两遍
        }

        int cap = Math.Min(16, d.Cores + 4);
        foreach (var k in new[] { 1, 2, 4, 8, 12, 16 })
        {
            if (k > cap) break;
            double best = double.MaxValue;
            for (int pass = 0; pass < 2; pass++)
            {
                var t = ReadPass(files, k, srcDir);
                if (t > 0 && t < best) best = t;
            }
            if (best < double.MaxValue)
            {
                d.Tau[k] = Math.Round(best, 1);
                log?.Invoke(I18n.T("bench.stepTau", k, d.Tau[k]));
            }
        }

        // 膝点：第一个进入最优 5% 的分片数
        if (d.Tau.Count > 0)
        {
            double min = d.Tau.Values.Min();
            d.Knee = d.Tau.Where(x => x.Value <= min * 1.05).Min(x => x.Key);
        }
        if (d.Knee > 0) log?.Invoke(I18n.T("bench.stepKnee", d.Knee));
        d.RSeqMbS = SeqReadMbS(srcDir, files);
        if (d.RSeqMbS > 0) log?.Invoke(I18n.T("bench.stepSeq", d.RSeqMbS));
        if (full) ProbeZstd(d, srcDir, files, log);
        return d;
    }

    /// 抽样：最多 max 个文件，或攒够 minBytes（两者先到者为准）
    const long SampleFileCap = 16L << 20;      // 单个文件最多取这么大（大文件对压缩率没代表性，还会把样本撑爆）
    const long SampleTotalCap = 32L << 20;     // 样本总量上限

    static List<(string rel, long len)> SampleFiles(string root, int max, long minBytes = 0)
    {
        var list = new List<(string, long)>();
        long got = 0;
        try
        {
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var fi in new DirectoryInfo(root).EnumerateFileSystemInfos("*", opt))
            {
                if (fi is not FileInfo f || f.Length <= 0) continue;
                if (f.Length > SampleFileCap) continue;          // 超大文件不进样本（3D Objects 里 548 MB 的 zip 就是坑）
                list.Add((Path.GetRelativePath(root, f.FullName), f.Length));
                got += f.Length;
                // 至少凑够 8 个文件再按字节收手（否则几个大文件就把样本掐死在 2 个）
                if (list.Count >= max || (list.Count >= 8 && got >= Math.Max(minBytes, SampleTotalCap))) break;
            }
        }
        catch { }
        return list;
    }

    /// 一批文件用 lanes 条线程各读一遍，返回「每文件 µs」
    static double ReadPass(List<(string rel, long len)> files, int lanes, string root)
    {
        int idx = -1;
        var sw = Stopwatch.StartNew();
        var ths = new Thread[lanes];
        for (int i = 0; i < lanes; i++)
        {
            ths[i] = new Thread(() =>
            {
                while (true)
                {
                    int j = Interlocked.Increment(ref idx);
                    if (j >= files.Count) break;
                    ReadOne(Path.Combine(root, files[j].rel));
                }
            }) { IsBackground = true };
            ths[i].Start();
        }
        foreach (var t in ths) t.Join();
        sw.Stop();
        return files.Count == 0 ? 0 : sw.Elapsed.TotalMilliseconds * 1000.0 / files.Count;
    }

    static void ReadOne(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                                          64 * 1024, FileOptions.SequentialScan);
            var buf = new byte[64 * 1024];
            long left = 4L << 20;   // 单文件最多读 4 MiB，避免大文件把探针拖长
            int n;
            while (left > 0 && (n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left))) > 0) left -= n;
        }
        catch { }
    }

    static double SeqReadMbS(string root, List<(string rel, long len)> files)
    {
        try
        {
            var big = files.OrderByDescending(f => f.len).FirstOrDefault();
            if (big.len < (4L << 20)) return 0;
            var path = Path.Combine(root, big.rel);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                                          1 << 20, FileOptions.SequentialScan);
            var buf = new byte[1 << 20];
            long total = 0, cap = 64L << 20;
            var sw = Stopwatch.StartNew();
            int n;
            while (total < cap && (n = fs.Read(buf, 0, buf.Length)) > 0) total += n;
            sw.Stop();
            return total == 0 || sw.Elapsed.TotalSeconds <= 0 ? 0 : Math.Round(total / 1048576.0 / sw.Elapsed.TotalSeconds, 1);
        }
        catch { return 0; }
    }

    /// 直接读样本文件拼成一个原始块（最多 32 MiB），给 tar 清单不可用时兜底
    static bool RawSample(string root, List<(string rel, long len)> files, string dest)
    {
        try
        {
            long cap = 32L << 20, total = 0;
            using var o = File.Create(dest);
            var buf = new byte[1 << 20];
            foreach (var f in files)
            {
                if (total >= cap) break;
                try
                {
                    using var s = File.OpenRead(Path.Combine(root, f.rel));
                    int n;
                    while (total < cap && (n = s.Read(buf, 0, buf.Length)) > 0) { o.Write(buf, 0, n); total += n; }
                }
                catch { }
            }
            return total > 0;
        }
        catch { return false; }
    }

    static void ProbeZstd(BenchData d, string root, List<(string rel, long len)> files, Action<string>? log)
    {
        var work = Path.Combine(Settings.CacheRoot(), "fa-bench");
        try
        {
            try { Directory.Delete(work, true); } catch { }     // 上次异常退出的残留（可能是几个 GB）
            Directory.CreateDirectory(work);
            var sample = Path.Combine(work, "sample.tar");
            // 清单只认 ANSI 代码页：名字里有 emoji 之类的字符时根本不试 tar，直接用原始字节
            bool canTar = files.All(f => Engine.AnsiSafe(f.rel));
            if (canTar)
            {
                var listPath = Path.Combine(work, "list.txt");
                Engine.WriteFileList(new SystemFileSystem(), listPath, files.Select(f => f.rel));
                var (rc, _, err) = RunProc(ToolLocator.Tar(), new[] { "-cf", sample, "-C", root, "-T", listPath }, 60000);
                if (rc != 0 || !File.Exists(sample) || new FileInfo(sample).Length == 0)
                {
                    log?.Invoke(I18n.T("bench.sampleRaw", err ?? ""));
                    if (!RawSample(root, files, sample)) return;
                }
            }
            else
            {
                // 压的是字节内容，不需要 tar 头，所以直接拼样本
                log?.Invoke(I18n.T("bench.sampleRaw", ""));
                if (!RawSample(root, files, sample)) return;
            }

            long inLen = new FileInfo(sample).Length;
            double inMb = inLen / 1048576.0;
            int cores = Math.Max(1, d.Cores);
            foreach (var lv in new[] { 3, 9, 15 })
            {
                var st = new LaneStat();
                // 两次取小值 + 扣掉进程启动成本，否则小样本会把吞吐测成启动开销
                double Work(double ms) => Math.Max(0.02, (ms - d.SpawnZstdMs) / 1000.0);
                double bestStream = 0, bestLane = 0;
                for (int rep = 0; rep < 2; rep++)
                {
                    var (rc1, out1, _) = RunProc(ToolLocator.Zstd(), new[] { "--no-progress", "-T" + cores, "-" + lv, "-c", sample }, 120000);
                    if (rc1 == 0 && inMb > 0) bestStream = Math.Max(bestStream, inMb / Work(out1.ms));
                    var (rc2, out2, _) = RunProc(ToolLocator.Zstd(), new[] { "--no-progress", "-T2", "-" + lv, "-c", sample }, 120000);
                    if (rc2 == 0 && inMb > 0) bestLane = Math.Max(bestLane, inMb / Work(out2.ms));
                    if (out2.len > 0 && inLen > 0) st.Ratio = Math.Round((double)out2.len / inLen, 3);
                }
                st.StreamMbS = Math.Round(bestStream, 1);
                st.LaneMbS = Math.Round(bestLane, 1);
                if (st.StreamMbS > 0 || st.LaneMbS > 0)
                {
                    d.Zstd[lv] = st;
                    log?.Invoke(I18n.T("bench.stepZstd", lv, st.StreamMbS, st.LaneMbS, st.Ratio));
                }
            }
        }
        catch (Exception e) { log?.Invoke(I18n.T("bench.sampleFail", e.Message)); }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

}
