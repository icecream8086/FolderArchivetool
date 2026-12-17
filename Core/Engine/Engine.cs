using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FolderArchiver;

public sealed class JobState
{
    public long SrcBytes;
    public long OutBytes;
    public long Entries;
    public long TotalBytes;
    public double Speed;
    public long LastBytes;
    public TimeProvider Clock = TimeProvider.System;
    public long LastTick = TimeProvider.System.GetTimestamp();
    public long StartTimestamp = TimeProvider.System.GetTimestamp();
    public double Elapsed => Clock.GetElapsedTime(StartTimestamp).TotalSeconds;
}

public sealed class JobResult
{
    public bool Ok;
    public string Final = "";
    public long Bytes;
    public long Entries;
    public double Seconds;
    public JobError? Failure;
    /// 兼容只读文案：统一来自结构化 Failure（不再单独维护一份自由文本）
    public string Error => Failure?.Text ?? "";
    public int Parts;
    public List<string> Warnings = new();
    public string Manifest = "";
    public List<string> Volumes = new();
}

public sealed class Job : IDisposable
{
    // ---- 一次作业的“公共脸面” ----
    public string Kind = "";
    public string Final = "";
    public string DisplaySource = "";
    public JobState St = new();
    public volatile bool IsDone;
    public volatile bool Cancelled;
    public JobResult? Result;

    // ---- 单流三段（tar → zstd → 落盘/上传）----
    internal sealed class StreamChain
    {
        public IToolProcess? Tar, Zstd;
        public Stream? Part;
        public VolumeWriter? PartVol;
        public IJobWorker? P1, P2, L1, L2;
        public Task? Upload;
        public Stream? S3Stream;
    }

    // ---- 分段解包（每段一对 zstd/tar）----
    internal sealed class SegmentSet
    {
        public readonly List<IToolProcess> Zstds = new();
        public readonly List<IToolProcess> Tars = new();
        public readonly List<IJobWorker> Threads = new();
        public SegmentsInfo? Info;
    }

    // ---- 车道流水（tar 车道 → 压缩车道 → 写线程）----
    internal sealed class PipeState
    {
        public Task? Task;
        public JobError? Error;
        public string Dir = "";
        public readonly List<IToolProcess> Procs = new();          // 流水里起过的所有进程（取消时统一杀）
        public long DoneBytes, DoneFiles;                          // 已完成 unit 的源字节 / 文件数
        public readonly ConcurrentDictionary<int, string> Units = new();  // 正在打的 unit：idx → 临时 tar
    }

    internal readonly StreamChain Stream = new();
    internal readonly SegmentSet Seg = new();
    internal readonly PipeState Pipe = new();

    // ---- 作业参数与产物 ----
    internal int VolumeMb;
    internal IJobWorker? Monitor;
    internal List<string> Warn = new();
    internal Func<JobResult> Complete = () => new JobResult();
    internal int UploadParts;
    internal string MpDir;
    internal bool WantManifest;
    internal ManifestFormat MfFormat = ManifestFormat.Txt;
    internal string SrcFull = "";
    internal List<string> IgnoredRoots = new();   // .gitignore 过滤出的最外层被忽略路径
    internal int Level, Threads;
    internal int ShardUsed = 1;
    internal string S3Key;
    internal string ResumedFile;
    internal List<string> ResumeVolumes;
    internal string VolBaseName;
    public string PlanNote { get; internal set; } = "";
    internal string PackMode = "single";
    internal long ScannedFiles;
    internal double PackSeconds;      // 只算 tar/压缩阶段（不含扫描、写档案），给自学习用
    internal long PackStartTs;
    internal EngineRuntime Runtime = null!;
    readonly CancellationTokenSource cts = new();
    readonly TaskCompletionSource<JobResult> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object failureGate = new();
    readonly List<JobError> failures = new();

    public CancellationToken Token => cts.Token;

    /// 后台线程/管道/驱动记录根因（线程安全）；失败汇总时优先取它，而不是最后一条工具 stderr
    internal void RecordFailure(JobError e) { lock (failureGate) failures.Add(e); }
    internal JobError? FirstFailure() { lock (failureGate) return failures.Count > 0 ? failures[0] : null; }
    internal JobError? LastWarningAsError()
    {
        lock (Warn) return Warn.Count > 0 ? new JobError(JobErrorKind.Warning, Warn[^1]) : null;
    }
    /// 管道/存储根因优先；没有记录时退到最后一条警告
    internal JobError? RootFailure()
    {
        lock (failureGate)
        {
            foreach (var kind in new[] { JobErrorKind.Storage, JobErrorKind.InputIo, JobErrorKind.OutputIo })
            {
                var hit = failures.FirstOrDefault(f => f.Kind == kind);
                if (hit != null) return hit;
            }
            if (failures.Count > 0) return failures[0];
        }
        return LastWarningAsError();
    }

    /// 异步边界：调用方 await 它，不再轮询 IsDone
    public Task<JobResult> Completion => tcs.Task;
    internal void Finish(JobResult r) { Result = r; IsDone = true; tcs.TrySetResult(r); }

    public void RequestCancel()
    {
        Cancelled = true;
        try { cts.Cancel(); } catch { }
        try { if (Stream.Tar != null && !Stream.Tar.HasExited) Stream.Tar.Kill(true); } catch { }
        try { if (Stream.Zstd != null && !Stream.Zstd.HasExited) Stream.Zstd.Kill(true); } catch { }
        lock (Pipe.Procs) foreach (var p in Pipe.Procs) { try { if (!p.HasExited) p.Kill(true); } catch { } }
        foreach (var p in Seg.Zstds.Concat(Seg.Tars)) { try { if (!p.HasExited) p.Kill(true); } catch { } }
    }

    public void Dispose()
    {
        try { Stream.Part?.Dispose(); } catch { }
        try { Stream.S3Stream?.Dispose(); } catch { }
    }
}

public static partial class Engine
{
    /// bsdtar 的 -T 清单是按**当前 ANSI 代码页**解析的（实测：UTF-8/BOM/UTF-16 都会被它当成乱码，
    /// 只有 ANSI(如 CP936) 能正确读到中文名）。所以这里按内容挑编码：纯 ASCII 用 UTF-8，
    /// 含非 ASCII 就用系统 ANSI —— 前提是这个树里所有名字都得能在 ANSI 里表示。
    // .NET 里 Encoding.GetEncoding(0) 其实是 UTF-8，不是系统 ANSI！必须显式取代码页并注册 provider

    // bsdtar 用的是**系统 ANSI 代码页(GetACP)**，不是 .NET 的 CurrentCulture（UI 语言可能是 en-US，
    // 但 ACP 仍是 936；用 CurrentCulture 会把中文名误判成“表示不了”）
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint GetACP();

    public static int AnsiCodePage
    {
        get
        {
            try
            {
                uint cp = GetACP();
                if (cp > 0) return (int)cp;
            }
            catch { }
            try { return System.Globalization.CultureInfo.InstalledUICulture.TextInfo.ANSICodePage; }
            catch { return 936; }
        }
    }

    static System.Text.Encoding Ansi(bool strict)
    {
        if (!strict) return System.Text.Encoding.GetEncoding(AnsiCodePage);
        try { System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); } catch { }
        return System.Text.Encoding.GetEncoding(AnsiCodePage,
            System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ReplacementFallback);
    }

    static readonly System.Text.Encoding AnsiStrict = Ansi(true);

    public static bool AnsiSafe(string rel)
    {
        try { AnsiStrict.GetBytes(rel); return true; } catch { return false; }
    }

    /// 写 tar 的 -T 清单（自动挑编码）
    public static void WriteFileList(IFileSystem fs, string path, IEnumerable<string> lines)
    {
        var arr = lines as IList<string> ?? lines.ToList();
        bool ascii = arr.All(l => l.All(c => c < 128));
        var enc = ascii ? new System.Text.UTF8Encoding(false) : Ansi(false);
        fs.WriteAllLines(path, arr, enc);
    }

    /// 归档里是否带顶层目录：看第一条 entry 是否是 "<dir>/"
    public static bool HasTopLevel(IToolRunner tools, string archivePath)
    {
        try
        {
            using var p = tools.Start(new ToolLaunch("tar.exe", "tar.exe", new[] { "-tf", archivePath }, null, true, false, false));
            using var sr = new StreamReader(p.StandardOutput);
            var line = sr.ReadLine();
            try { if (!p.HasExited) p.Kill(true); } catch { }
            return line != null && line.Replace('\\', '/').EndsWith("/");
        }
        catch { return false; }
    }

    public static bool HasNonBmp(string s)
    {
        for (int i = 0; i < s.Length; i++) if (char.IsSurrogate(s[i])) return true;
        return false;
    }

    /// 一次遍历同时拿到：总字节数、文件数、含 emoji/非 BMP 的条目
    /// （原来是 FindNonBmp + StartScan 各扫一遍，小文件多时白跑一遍 IO）
    public sealed class SourceScan
    {
        public long Bytes;
        public long Files;
        public List<string> NonBmp = new();
        public List<string>? Rels;      // 一次遍历就把清单收下来，别为分片再走一遍目录树
        public long BigBytes;           // ≥8 MiB 的文件占了多少字节（决定值不值得并行分片）
    public long Dirs;               // 目录数（tar 会把目录算成一个条目，流水的清单只有文件）
    public List<string> Unsafe = new();
    public List<string> IgnoredRoots = new();   // 最外层被 .gitignore 忽略的路径（形状：bin、sub/tmp）
    }

    public static SourceScan ScanSource(IFileSystem fs, string root, Func<string, bool, bool>? ignore = null, int maxEmoji = 20, List<string>[]? shardLists = null,
                                        bool collect = false)
    {
        var scan = new SourceScan();
        if (collect) scan.Rels = new List<string>();
        int round = 0;
        try
        {
            foreach (var info in fs.EnumerateTree(root, ignoreInaccessible: true))
            {
                var rel = Path.GetRelativePath(root, info.FullName);
                // 统一成 '/'（.gitignore 语义与 tar 的参数都用正斜杠）
                var relNorm = rel.Replace('\\', '/');
                if (ignore != null && ignore(relNorm, info.IsDirectory))
                {
                    // 只记“最外层被忽略的路径”：tar 侧用它做 --exclude，子项不必再列
                    if (!PathRules.UnderAnyRoot(relNorm, scan.IgnoredRoots)) scan.IgnoredRoots.Add(relNorm);
                    continue;
                }

                // bsdtar 把路径转 wchar_t 失败时会**崩溃**（实测 0xC0000005），
                // 所以先把「当前代码页表示不了」的名字挑出来：emoji 在任何代码页都不行，中文在 1252 下也不行
                if (scan.NonBmp.Count < maxEmoji && HasNonBmp(rel)) scan.NonBmp.Add(rel);
                if (scan.Unsafe.Count < 20 && !AnsiSafe(rel)) scan.Unsafe.Add(rel);

                if (!info.IsDirectory)
                {
                    scan.Files++;
                    scan.Bytes += info.Length;
                    if (info.Length >= (8L << 20)) scan.BigBytes += info.Length;
                    scan.Rels?.Add(rel);
                    if (shardLists != null && shardLists.Length > 0)
                    {
                        // 轮转分配：小文件均匀摊到各片
                        shardLists[round++ % shardLists.Length].Add(rel);
                    }
                }
                else
                {
                    scan.Dirs++;
                    // 目录也进清单：tar -T 接受目录，这样空目录不会在流水模式里丢掉
                    scan.Rels?.Add(rel);
                    if (shardLists != null && shardLists.Length > 0) shardLists[round++ % shardLists.Length].Add(rel);
                }
            }
        }
        catch { }
        return scan;
    }

    static IToolProcess StartTar(Job job, IEnumerable<string> args, string? workDir, bool stdout, bool stderr, bool stdin = false)
        => job.Runtime.Tools.Start(new ToolLaunch("tar.exe", "tar.exe", args.ToArray(), workDir, stdout, stderr, stdin));

    static IToolProcess StartZstd(Job job, IEnumerable<string> args, string? workDir, bool stdout, bool stderr, bool stdin = false)
        => job.Runtime.Tools.Start(new ToolLaunch("zstd.exe", null, args.ToArray(), workDir, stdout, stderr, stdin));

    static readonly System.Buffers.ArrayPool<byte> Pool = System.Buffers.ArrayPool<byte>.Shared;

    /// 解包用：打包时把每个 zstd 帧里的 tar EOF 都砍掉了（整卷末尾只留一份），
    /// 所以分段解包时要在关流前替这一帧补回 1024 B 零，否则 tar 会报 unexpected EOF（甚至非零退出）
    /// tar 收尾：每次关闭前补 1024 字节 EOF（单测可直接验证）
    public sealed class TailEofStream : Stream
    {
        readonly Stream _inner;
        bool _closed;
        public TailEofStream(Stream inner) => _inner = inner;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => _inner.Write(b, o, c);
        public override void Close()
        {
            if (_closed) return;
            _closed = true;
            try { _inner.Write(new byte[1024], 0, 1024); _inner.Flush(); } catch { }
            try { _inner.Close(); } catch { }
        }
        protected override void Dispose(bool disposing) { if (disposing) { try { Close(); } catch { } } base.Dispose(disposing); }
    }

    static IJobWorker Copy(Job job, Stream from, Stream to, bool count,
        JobErrorKind readKind = JobErrorKind.Pipe, JobErrorKind writeKind = JobErrorKind.Pipe)
    {
        return job.Runtime.Executor.StartThread(() =>
        {
            var buf = Pool.Rent(1 << 20);
            try
            {
                void Record(JobErrorKind kind, Exception ex)
                {
                    var err = new JobError(kind, "pipe: " + ex.Message);
                    job.RecordFailure(err);
                    lock (job.Warn) job.Warn.Add(err.Message);
                }
                while (true)
                {
                    int n;
                    try { n = from.Read(buf, 0, buf.Length); }
                    catch (Exception ex) { Record(readKind, ex); break; }
                    if (n <= 0) break;
                    try { to.Write(buf, 0, n); }
                    catch (Exception ex) { Record(writeKind, ex); break; }
                    if (count) Interlocked.Add(ref job.St.SrcBytes, n);
                }
            }
            finally
            {
                Pool.Return(buf);
                try { to.Flush(); to.Close(); } catch { }
            }
        }, "fa-pipe-copy");
    }

    static IJobWorker Lines(Job job, StreamReader sr, string name)
    {
        return job.Runtime.Executor.StartThread(() =>
        {
            try
            {
                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    Interlocked.Increment(ref job.St.Entries);
                    if (line.StartsWith("tar:") || line.StartsWith("tar.exe:") || line.StartsWith("zstd:"))
                        lock (job.Warn) job.Warn.Add(line);
                }
            }
            catch { }
        }, name);
    }

    static void AttachMonitor(Job job, bool toS3, bool staged, string? pendingPart, string? pendingFinal)
    {
        job.Monitor = job.Runtime.Executor.StartThread(() =>
        {
            var clock = job.Runtime.Clock;
            var reporter = job.Runtime.Reporter;
            var lastReport = clock.GetTimestamp();
            try
            {
                // 看门狗：上传失败或进程卡住时主动杀，避免管道互相等待
                var deadline = clock.GetUtcNow().AddHours(12);
                while (clock.GetUtcNow() < deadline)
                {

                    if (clock.GetElapsedTime(lastReport).TotalMilliseconds >= 250)
                    {
                        Tick(job);
                        try { reporter.Progress(job.St); } catch { }
                        lastReport = clock.GetTimestamp();
                    }

                    bool tExit = job.Stream.Tar == null || job.Stream.Tar.HasExited;
                    bool zExit = job.Stream.Zstd == null || job.Stream.Zstd.HasExited;
                    bool segExit = job.Seg.Tars.Count == 0 || job.Seg.Tars.All(x => x.HasExited);
                    bool pipeExit = job.Pipe.Task == null || job.Pipe.Task.IsCompleted;
                    if (tExit && zExit && segExit && pipeExit)
                    {
                        if (job.PackStartTs > 0 && job.PackSeconds <= 0) job.PackSeconds = Math.Max(0, clock.GetElapsedTime(job.PackStartTs).TotalSeconds);
                        break;
                    }
                    job.Runtime.Executor.Sleep(150);
                }
                job.Stream.P1?.Join(10000);
                job.Stream.P2?.Join(10000);
                job.Stream.L1?.Join(3000);
                job.Stream.L2?.Join(3000);
                foreach (var t in job.Seg.Threads) t.Join(10000);
                foreach (var p in job.Seg.Zstds) { try { if (!p.HasExited) p.WaitForExit(5000); } catch { } }
                foreach (var p in job.Seg.Tars) { try { if (!p.HasExited) p.WaitForExit(5000); } catch { } }
                try { job.Stream.Upload?.Wait(30000); } catch { }
                try { job.Stream.Tar?.WaitForExit(5000); } catch { }
                try { job.Stream.Zstd?.WaitForExit(5000); } catch { }
                try { job.Pipe.Task?.Wait(10 * 60 * 1000); } catch { }

                var res = job.Complete();
                if (job.Cancelled) { res.Ok = false; res.Failure = new JobError(JobErrorKind.Cancelled, I18n.T("e.cancelled")); }
                job.Result = res;
            }
            catch (Exception ex)
            {
                reporter.Error(I18n.T("e.internalJob"), ex);
                job.Result = new JobResult { Ok = false, Final = job.Final, Failure = new JobError(JobErrorKind.Internal, I18n.T("e.internal", ex.Message)) };
            }
            finally
            {
                try
                {
                    var r = job.Result;
                    if (r == null) reporter.Warn(I18n.T("e.noResult"));
                    else if (r.Ok) reporter.Info(I18n.T("e.done", r.Final, r.Bytes, r.Entries, r.Seconds));
                    else reporter.Error(I18n.T("e.failed", r.Error));
                    foreach (var w in r?.Warnings ?? new List<string>()) reporter.Warn(w);
                    // 自学习：把这次实测的端到端每文件耗时按分片数归档回 bench.toml
                    if (r is { Ok: true })
        {
            // 自学习用「打包阶段」耗时：单流与流水的可比性靠这个，不然扫描时间会把单流算得更慢
            double sec = job.PackSeconds > 0 ? job.PackSeconds : r.Seconds;
            job.Runtime.Benchmark.Learn((int)job.ScannedFiles, r.Bytes, sec, job.ShardUsed, job.Level, job.SrcFull);
        }
                }
                catch { }
                job.Finish(job.Result ?? new JobResult { Ok = false, Failure = new JobError(JobErrorKind.Unknown, I18n.T("e.unknown")) });
            }
        }, "fa-monitor");
    }


    public static void Tick(Job job)
    {
        var st = job.St;
        var now = st.Clock.GetTimestamp();
        var dt = st.Clock.GetElapsedTime(st.LastTick, now).TotalSeconds;
        if (dt >= 0.3)
        {
            var cur = job.Kind == "archive" ? st.OutBytes : st.SrcBytes;
            var inst = (cur - st.LastBytes) / dt;
            if (inst < 0) inst = 0;
            st.Speed = st.Speed <= 0 ? inst : st.Speed * 0.6 + inst * 0.4;
            st.LastBytes = cur;
            st.LastTick = now;
            if (job.Kind == "archive" && job.Stream.Part != null)
            {
                try { st.OutBytes = job.Stream.Part.Length; } catch { }
            }
        }
    }
}