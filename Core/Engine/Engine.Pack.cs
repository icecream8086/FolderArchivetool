using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FolderArchiver;
public static partial class Engine
{
    // ---------------- 车道流水（tar 车道 → 压缩车道 → 单写线程）----------------
    static readonly byte[] TarEof = new byte[1024];    // 整体末尾补的两个 tar EOF 块
    const long InflightCapBytes = 1L << 30;            // 正在打+待压的临时 tar 总量上限（1 GiB）

    /// 在飞临时 tar 的总字节（背压用；文件被删/正在建都当 0）
    static long InflightBytes(Job job)
    {
        long total = 0;
        foreach (var kv in job.Pipe.Units)
        {
            try { total += job.Runtime.Files.FileLength(kv.Value); } catch { }
        }
        return total;
    }

    /// 清掉缓存里陈旧的 fa-shard-* （本次目录除外；旧作业被 kill 时会残留，几十 GB 都可能）
    static void CleanStaleShards(Job job, string keep)
    {
        try
        {
            var root = job.Runtime.CacheRoot;
            if (string.IsNullOrEmpty(root) || !job.Runtime.Files.DirectoryExists(root)) return;
            foreach (var d in job.Runtime.Files.EnumerateDirectories(root, "fa-shard-*"))
            {
                if (string.Equals(d, keep, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var last = job.Runtime.Files.GetLastWriteTime(d);
                    if ((job.Runtime.Clock.GetLocalNow().DateTime - last).TotalMinutes < 10) continue;   // 可能还有别的作业在跑
                    job.Runtime.Files.DeleteDirectory(d, true);
                    job.Runtime.Reporter.Info("清理陈旧分片目录：" + d);
                }
                catch { }
            }
        }
        catch { }
    }

    sealed class Frame
    {
        public byte[]? Data;       // 小帧：压缩结果在内存里
        public string? Direct;     // 大帧：压缩后落临时文件，写线程再流进 sink
        public int Files;
    }

    /// 车道流水：M 条 tar 车道（写临时 tar）+ C 条压缩车道 + 1 个写线程。
    /// 谁打完谁进压缩队列，压缩完的帧按**完成顺序**追加进 sink（tar 段顺序无关，整卷末尾统一补 EOF）。
    /// 临时 tar 用「字节封顶 + 总量背压」限制，几十 GB 的树也不会把缓存盘顶爆。
    static void PackPipeline(Job job, List<string>[] units, string tarWorkDir, string[] excludes, string topPrefix,
                             int lanes, int compLanes, int level, Stream sink, long totalBytes, long totalFiles, double estSec = 0)
    {
        var info = new SegmentsInfo();
        job.Seg.Info = info;
        var dir = job.Pipe.Dir;

        // 清单先落盘（tar 只认文件；带顶层目录时补 <leaf>\ 前缀）
        var lists = new string[units.Length];
        for (int i = 0; i < units.Length; i++)
        {
            var lp = Path.Combine(dir, "list" + i + ".txt");
            var lines = topPrefix.Length > 0 ? units[i].Select(r => topPrefix + r) : units[i];
            WriteFileList(job.Runtime.Files, lp, lines);
            lists[i] = lp;
        }

        job.Pipe.Task = job.Runtime.Executor.Run(() =>
        {
            // 每条压缩车道给多少线程：车道多就少给（避免超额订阅），车道少就多给
            int zThreads = Math.Clamp(Environment.ProcessorCount / Math.Max(1, compLanes), 1, 4);
              Exception? pipeError = null;   // 车道异常以前被 catch 吞掉 → 空归档还报成功
            var startedAt = job.Runtime.Clock.GetTimestamp();
            long peakBytes = 0;
            job.Runtime.Reporter.UiLine(I18n.T("ui.pipeStart", units.Length, lanes, compLanes, level));
            var unitQ = new BlockingCollection<int>(units.Length);
            var shardQ = new BlockingCollection<(int idx, string path)>(Math.Max(2, lanes * 2));
            var frameQ = new BlockingCollection<Frame>(2);           // 写盘慢时最多压 2 帧在前面
            for (int i = 0; i < units.Length; i++) unitQ.Add(i);
            unitQ.CompleteAdding();

            var tarTasks = new List<Task>();
            for (int lane = 0; lane < lanes; lane++)
            {
                tarTasks.Add(job.Runtime.Executor.Run(() =>
                {
                    foreach (var idx in unitQ.GetConsumingEnumerable())
                    {
                        if (job.Cancelled) return;
                        // 背压：临时 tar 是「原样大小」，限制在飞总量，别把缓存盘（常是 C:）顶爆
                        while (!job.Cancelled && InflightBytes(job) > InflightCapBytes) job.Runtime.Executor.Sleep(120);
                        if (job.Cancelled) return;

                        var shardPath = Path.Combine(dir, "u" + idx + ".tar");
                        // --no-recursion：清单里已经列出每个文件与目录，tar 不能再顺着目录往下走，
                    // 否则「带目录的清单」会把子目录内容重复打包 N 层（实测 802 条 → 2406 条）
                    var args = new List<string> { "--no-recursion", "-cf", shardPath, "-C", tarWorkDir };
                        foreach (var ex in excludes) args.Add(ex);
                        args.Add("-T"); args.Add(lists[idx]);

                        job.Pipe.Units[idx] = shardPath;          // 进度采样：看这个临时 tar 长多大
                        using var tp = StartTar(job, args, null, false, true);
                        lock (job.Pipe.Procs) job.Pipe.Procs.Add(tp);
                        var err = new StringBuilder();
                        var drain = job.Runtime.Executor.StartThread(() =>
                        {
                            try { string? l; while ((l = tp.StandardError.ReadLine()) != null) if (err.Length < 2000) err.AppendLine(l); }
                            catch { }
                        }, "fa-tar-stderr");
                        tp.WaitForExit();
                        drain.Join(3000);
                        job.Pipe.Units.TryRemove(idx, out _);
                        if (tp.ExitCode != 0)
                            throw new IOException(I18n.T("e.shardFailed", idx, tp.ExitCode) + (err.Length > 0 ? "；" + err.ToString().Trim() : ""));

                        // 去掉尾部 1024 B 的 tar EOF（写普通文件时 bsdtar 不做 10 KiB 记录填充，所以正好去掉 1024）
                        try
                        {
                            using var fs = job.Runtime.Files.Open(shardPath, FileMode.Open, FileAccess.Write, FileShare.None);
                            if (fs.Length >= 1024) fs.SetLength(fs.Length - 1024);
                        }
                        catch { }

                        shardQ.Add((idx, shardPath));
                    }
                }));
            }

            var compTasks = new List<Task>();
            for (int c = 0; c < Math.Max(1, compLanes); c++)
            {
                compTasks.Add(job.Runtime.Executor.Run(() =>
                {
                    foreach (var (idx, path) in shardQ.GetConsumingEnumerable())
                    {
                        if (job.Cancelled) return;
                        long len = 0;
                        try { len = job.Runtime.Files.FileLength(path); } catch { }
                        if (len > (16L << 20))
                        {
                            // 大 unit：压成临时帧文件，写线程再推进 sink（内存不随体积涨）
                            var framePath = path + ".zst";
                            using (var src = job.Runtime.Files.OpenRead(path))
                            using (var dst = job.Runtime.Files.Create(framePath))
                                CompressTo(src, dst, level, zThreads, job);
                            try { job.Runtime.Files.DeleteFile(path); } catch { }        // 裸 tar 立刻删，别占盘
                            frameQ.Add(new Frame { Direct = framePath, Files = units[idx].Count });
                        }
                        else
                        {
                            var data = CompressToArray(path, level, zThreads, job);
                            try { job.Runtime.Files.DeleteFile(path); } catch { }
                            frameQ.Add(new Frame { Data = data, Files = units[idx].Count });
                        }
                        Interlocked.Add(ref job.Pipe.DoneFiles, units[idx].Count);
                        if (totalFiles > 0)
                            Interlocked.Add(ref job.Pipe.DoneBytes, totalBytes * units[idx].Count / totalFiles);
                    }
                }));
            }

            _ = job.Runtime.Executor.Run(async () =>
            {
              try { await Task.WhenAll(tarTasks); } catch (Exception ex) { pipeError ??= ex; }
                shardQ.CompleteAdding();
              try { await Task.WhenAll(compTasks); } catch (Exception ex) { pipeError ??= ex; }
                frameQ.CompleteAdding();
            });

            // 进度：正在写的临时 tar 的当前长度 ≈ 已打包源字节（几十秒才打完一个 unit 时也看得见在动）
            var progressThread = job.Runtime.Executor.StartThread(() =>
            {
                while (!job.Cancelled)
                {
                    long inflight = InflightBytes(job);
                    if (inflight > peakBytes) peakBytes = inflight;      // 缓存峰值（就是“会不会把 C 盘吃满”的指标）
                    job.St.SrcBytes = Math.Min(totalBytes, Interlocked.Read(ref job.Pipe.DoneBytes) + inflight);
                    job.St.Entries = Math.Max(job.St.Entries, Interlocked.Read(ref job.Pipe.DoneFiles));
                    // 退出条件：所有 unit 的源字节都记完，且没有在飞的临时 tar
                    // （原来写成 frameQ/Pipe.Units 都空就 break —— 一开始就是空的，线程立刻退出，进度和峰值全 0）
                    if (Interlocked.Read(ref job.Pipe.DoneBytes) >= totalBytes && job.Pipe.Units.IsEmpty) break;
                    job.Runtime.Executor.Sleep(200);
                }
            }, "fa-pipe-progress");

            long offset = 0;
            try
            {
                foreach (var f in frameQ.GetConsumingEnumerable())
                {
                    long before = sink.Position;
                    if (f.Data != null) sink.Write(f.Data, 0, f.Data.Length);
                    else
                    {
                        using var fs = job.Runtime.Files.OpenRead(f.Direct!);
                        var buf = new byte[1 << 20];
                        int n;
                        while ((n = fs.Read(buf, 0, buf.Length)) > 0) sink.Write(buf, 0, n);
                    }
                    long len = sink.Position - before;
                    info.Segments.Add(new SegmentsInfo.Segment { Offset = before, Length = len, Files = f.Files });
                    offset += len;
                    job.St.OutBytes = offset;
                    if (info.Segments.Count % 5 == 0 || info.Segments.Count == units.Length)
                        job.Runtime.Reporter.UiLine(I18n.T("ui.pipeProgress", info.Segments.Count, units.Length,
                            totalBytes > 0 ? (int)(Math.Min(offset, totalBytes) * 100 / totalBytes) : 0, info.Segments.Count));
                    if (f.Direct != null) { try { job.Runtime.Files.DeleteFile(f.Direct); } catch { } }
                }
                if (job.Cancelled) throw new OperationCanceledException();
                // 整卷收尾的 tar EOF 必须也在 zstd 帧里，否则文件尾是裸字节，zstd -t 会报 unsupported format
                var eofFrame = CompressEof(level, zThreads, job);
                sink.Write(eofFrame, 0, eofFrame.Length);
                offset += eofFrame.Length;
                sink.Flush();
            }
            finally
            {
                info.TotalBytes = offset;
                job.St.OutBytes = offset;
                job.St.Entries = Math.Max(job.St.Entries, Interlocked.Read(ref job.Pipe.DoneFiles));   // 别让收尾数字比实际少（清单里已含目录）
                job.Pipe.Units.Clear();
                try { unitQ.Dispose(); } catch { }
                try { shardQ.Dispose(); } catch { }
                try { frameQ.Dispose(); } catch { }
                if (!job.Cancelled)
                {
                    try { job.Runtime.Files.DeleteDirectory(dir, true); } catch { }
                    double sec = job.Runtime.Clock.GetElapsedTime(startedAt).TotalSeconds;
                    job.Runtime.Reporter.Info(I18n.T("e.framesDone", info.Segments.Count, info.TotalBytes));
                    double outMb = info.TotalBytes / 1048576.0;
              if (pipeError != null) throw new IOException(I18n.T("e.pipeFailed", pipeError.Message), pipeError);
                    job.Runtime.Reporter.UiLine(I18n.T("ui.pipeDone", info.Segments.Count, sec.ToString("0.0"),
                        (peakBytes / 1048576.0).ToString(outMb < 1 || peakBytes < 1048576 ? "0.00" : "0.0"),
                        outMb.ToString(outMb < 1 ? "0.00" : "0.0"),
                        (sec > 0 ? (totalBytes / 1048576.0 / sec).ToString("0") : "0"),
                        estSec.ToString("0.0")));
                }
            }
        }).ContinueWith(t =>
        {
            if (t.IsFaulted && job.Pipe.Error == null)
                job.Pipe.Error = new JobError(JobErrorKind.Pipe, t.Exception?.GetBaseException().Message ?? I18n.T("e.unknown"));
        });
    }

    /// zstd 压缩：从任意源流压到任意目标流（-T1 因为多条车道并发，避免线程互相抢）
    static void CompressTo(Stream source, Stream target, int level, int threads, Job job)
    {
        using var zp = StartZstd(job, new[] { "--no-progress", "-T" + Math.Clamp(threads, 1, 8), "-" + level, "-c" }, null, true, true, true);
        lock (job.Pipe.Procs) job.Pipe.Procs.Add(zp);
        var feed = job.Runtime.Executor.StartThread(() =>
        {
            try
            {
                source.CopyTo(zp.StandardInput, 1 << 20);
                zp.StandardInput.Flush();
                zp.StandardInput.Close();
            }
            catch { }
        }, "fa-compress-feed");
        zp.StandardOutput.CopyTo(target, 1 << 20);
        feed.Join(600000);
        zp.WaitForExit();
        if (zp.ExitCode != 0) throw new IOException(I18n.T("e.framesFailed", 0, zp.ExitCode));
    }

    /// 小帧：压进内存
    static byte[] CompressToArray(string path, int level, int threads, Job job)
    {
        using var src = job.Runtime.Files.OpenRead(path);
        var ms = new MemoryStream();
        CompressTo(src, ms, level, threads, job);
        return ms.ToArray();
    }

    /// 收尾的 1024 B tar EOF：压成最后一帧
    static byte[] CompressEof(int level, int threads, Job job)
    {
        using var src = new MemoryStream(TarEof);
        var ms = new MemoryStream();
        CompressTo(src, ms, level, threads, job);
        return ms.ToArray();
    }

    // （CompressFrame / StreamFrameInto 已随「不落裸 tar」改造删除：帧在车道里直接产出）

}