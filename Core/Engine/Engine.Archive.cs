using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FolderArchiver;

public static partial class Engine
{
    /// 一次归档请求的上下文：阶段之间只传它，替代原来的 20 多个局部变量
    sealed class ArchiveCtx
    {
        public bool ToS3, ToMp, Staged, Pipelined, Resume;
        public double EstSec;                                  // 预计 tar 时长（用于对照实际）
        public int Level, Threads, VolumeMb, ShardCount;
        public string SrcFull = "", Parent = "", Leaf = "", Stamp = "";
        public string FileName = "", PendingPart = "", PendingFinal = "";
        public ObjectKey Key;
        public string TarWorkDir = "";
        public List<string> IgnoredRoots = new();               // .gitignore 过滤：最外层被忽略路径（tar --exclude）
        public Func<string, bool, bool>? Ignore;                  // .gitignore 过滤谓词（纯函数，幂等）
        public string[] ZstdArgs = Array.Empty<string>();
        public List<string> TarArgs = new();
        public List<string>[]? Units;
        public long TotalBytes, TotalFiles;
    }

    // ---------------- 归档（编排） ----------------
    public static Job StartArchive(ArchiveRequest r)
    {
        var ctx = new ArchiveCtx { ToS3 = r.Storage != null, VolumeMb = Math.Max(0, r.VolumeMb), Threads = r.Threads };
        ctx.ToMp = ctx.ToS3 && r.Multipart;

        var job = new Job { Kind = ctx.ToMp ? "archiveS3Mp" : (ctx.ToS3 ? "archiveS3" : "archive"), Runtime = r.Runtime };
        job.St.Clock = r.Runtime.Clock;
        job.St.StartTimestamp = r.Runtime.Clock.GetTimestamp();
        job.St.LastTick = job.St.StartTimestamp;
        PlanArchive(job, ctx, r.Source, r.Level, r.Threads, r.GitIgnorePath, r.Pack, r.Shards, r.VolumeMb);
        ApplyJobOptions(job, ctx, r.OutFileName, r.Manifest, r.ManifestFormat, r.Key, r.DestDir);

        if (PrepareSink(job, ctx, r.Storage, r.DestDir, r.Key, r.OutFileName))
        {
            HookupResume(job, ctx, r.Storage!, r.PartMb, r.UpThreads);   // 可续传：直接接上传
            return job;
        }

        BuildTarArgs(ctx, r.IncludeTopDir);
        OpenPartStream(job, ctx, r.Storage);
        RunPacker(job, ctx, r.Storage, r.PartMb, r.IncludeTopDir);

        job.Complete = MakeArchiveComplete(job, ctx, r.Storage, r.PartMb, r.UpThreads);
        AttachMonitor(job, ctx.ToS3, ctx.Staged, ctx.PendingPart, ctx.PendingFinal);
        return job;
    }

    /// 阶段一：扫描 + 调度决策（含分片/unit 划分、名字、日志）
    static void PlanArchive(Job job, ArchiveCtx ctx, string src, int level, int threads, string? gitIgnorePath,
                            string? pack, int shards, int volumeMb)
    {
        ctx.SrcFull = PathRules.NormalizeDir(src);
        ctx.Parent = Path.GetDirectoryName(ctx.SrcFull) ?? "";
        ctx.Leaf = Path.GetFileName(ctx.SrcFull) ?? "";
        if (string.IsNullOrEmpty(ctx.Parent) || string.IsNullOrEmpty(ctx.Leaf))
            throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.rootNotSupported")));
        if (!AnsiSafe(ctx.Leaf))
            throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.unsafeNames", 1, AnsiCodePage, ctx.Leaf)));

        ctx.Ignore = GitIgnoreSupport.Filter(job.Runtime.Files, gitIgnorePath);   // 排除规则唯一来源：.gitignore（取反/锚定交给轮子）

        // 一次遍历拿总数 + 清单（后面按 unit 轮转分配，不再走第二遍目录树）
        var scan = ScanSource(job.Runtime.Files, ctx.SrcFull, ctx.Ignore, 20, null, collect: true);
        ctx.IgnoredRoots = scan.IgnoredRoots;
        job.ScannedFiles = scan.Files;
        if (scan.IgnoredRoots.Count > 0) job.Runtime.Reporter.UiLine(I18n.T("e.ignoredRoots", scan.IgnoredRoots.Count));

        int cap = threads > 0 ? threads : Environment.ProcessorCount;
        var bench = job.Runtime.Benchmark.LoadFor(ctx.SrcFull);
        var plan = Planner.Create(job.Runtime.Files, scan, level, threads, ctx.SrcFull, cap, bench, pack ?? "single");

        ctx.ShardCount = plan.ShardCount;
        if (shards > 0) ctx.ShardCount = shards;                                  // 显式 --shards 覆盖
        if (ctx.ShardCount > 1 && scan.Files < 500) ctx.ShardCount = 1;           // 文件太少并行没意义
        if (ctx.ToS3 && !ctx.ToMp && volumeMb == 0 && ctx.ShardCount > 1)
        {
            // 纯流式上传没有 sink 可以喂帧（UI 也禁止这种组合）
            ctx.ShardCount = 1;
            job.Runtime.Reporter.Info(I18n.T("e.streamNoShard"));
        }
        job.ShardUsed = ctx.ShardCount;
        job.PackMode = pack ?? "single";
        ctx.Level = level = plan.Level;
        ctx.EstSec = plan.EstTarSec;
        ctx.TotalBytes = scan.Bytes;
        ctx.TotalFiles = scan.Files;

        // 分片要靠 -T 清单，而 bsdtar 清单只认 ANSI：有 emoji(非 BMP) 之类的名字就只能走单流
        if (ctx.ShardCount > 1 && scan.Rels != null)
        {
            var bad = scan.Rels.FirstOrDefault(r => !AnsiSafe(r));
            if (bad != null)
            {
                ctx.ShardCount = 1;
                job.Runtime.Reporter.UiLine(I18n.T("e.listEncodingSingle", bad));
            }
        }
        job.ShardUsed = ctx.ShardCount;

        // 有忽略时就别用递归 tar + 逐条 --exclude 了：忽略项多了会撞 Windows 命令行长度上限。
        // 扫描期已经把忽略项剔掉，这里强制走“清单驱动”（--no-recursion -T），一处逻辑管到底。
        if (scan.IgnoredRoots.Count > 0 && ctx.Units == null && scan.Rels != null)
        {
            ctx.ShardCount = 1;
            ctx.Units = new[] { scan.Rels };
            scan.Rels = null;
            job.Runtime.Reporter.UiLine(I18n.T("e.ignoredListMode", scan.IgnoredRoots.Count));
        }

        int unitCount = Math.Max(ctx.ShardCount, plan.Units);
        if (unitCount > 1 && scan.Rels != null)
        {
            ctx.Units = Enumerable.Range(0, unitCount).Select(_ => new List<string>()).ToArray();
            for (int i = 0; i < scan.Rels.Count; i++) ctx.Units[i % unitCount].Add(scan.Rels[i]);
            scan.Rels = null;                                                      // 分完即释放
        }
        // bsdtar 遇到「当前 ANSI 代码页表示不了」的名字会崩（0xC0000005）：
        // 实测连 --exclude 里带这种字符也会崩，所以只能拦下来报错，不能“跳过”。
        if (scan.Unsafe.Count > 0)
            throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.unsafeNames",
                scan.Unsafe.Count, AnsiCodePage, string.Join("\n  ", scan.Unsafe))));

        job.St.TotalBytes = scan.Bytes;
        string avg = scan.Files > 0 ? Fmt.Human(scan.Bytes / scan.Files) : "0 B";
        job.Runtime.Reporter.Info(I18n.T("e.planLog", scan.Files, Fmt.Human(scan.Bytes), avg, level)
            + (ctx.ShardCount > 1 ? I18n.T("e.planShardBenefit", ctx.ShardCount) : "")
            + (plan.Reason.Length > 0 ? I18n.T("e.planReason", plan.Reason) : ""));
        string decision = I18n.T("bench.decision", plan.TauUs, plan.K, plan.EstTarSec, ctx.ShardCount, bench.Runs);
        job.Runtime.Reporter.Info(decision);
        int unitsPlanned = Math.Max(ctx.ShardCount, plan.Units);
        string mode = unitsPlanned > 1 ? I18n.T("ui.modePipe") : I18n.T("ui.modeSingle");
        string why = plan.Reason.Length > 0 ? " · " + plan.Reason : "";
        job.Runtime.Reporter.UiLine(I18n.T("ui.decision", plan.TauUs, plan.K, mode, ctx.ShardCount, unitsPlanned,
            plan.EstTarSec.ToString("0.0"), level) + why);
        job.PlanNote = I18n.T("e.plan", scan.Files, avg, level)
                     + (ctx.ShardCount > 1 ? I18n.T("e.planShard", ctx.ShardCount) : "")
                     + I18n.T("e.planReason", decision);
    }

    /// 阶段二：把参数落到 Job 上（名字、档案格式）
    static void ApplyJobOptions(Job job, ArchiveCtx ctx, string? outFileName, bool manifest, string? manifestFormat, string? key, string? destDir = null)
    {
        var now = job.Runtime.Clock.GetLocalNow().DateTime;
        ctx.Stamp = now.ToString("yyyyMMdd_HHmmss");
        // 输出名走 OutputName（纯规则）：手动名 / 时间戳名 / 已存在就加 _2、_3…
        // 以前这里是 File.Create 直接截断：同名再跑一次会把上一份归档**静默覆盖**掉。
        Func<string, bool>? exists = string.IsNullOrEmpty(destDir) ? null : name => job.Runtime.Files.FileExists(Path.Combine(destDir, name));
        ctx.FileName = OutputName.Resolve(outFileName, ctx.Leaf, now, exists);
        if (!string.IsNullOrWhiteSpace(outFileName) && exists != null &&
            ctx.FileName != OutputName.FromUser(outFileName))
            job.Runtime.Reporter.UiLine(I18n.T("e.nameTaken", OutputName.FromUser(outFileName), ctx.FileName));
        job.VolumeMb = ctx.VolumeMb;
        job.WantManifest = manifest;
        job.MfFormat = string.Equals(manifestFormat, "json", StringComparison.OrdinalIgnoreCase) ? ManifestFormat.Json
                     : string.Equals(manifestFormat, "both", StringComparison.OrdinalIgnoreCase) ? ManifestFormat.Both
                     : ManifestFormat.Txt;
        job.SrcFull = ctx.SrcFull;
        job.IgnoredRoots = ctx.IgnoredRoots;
        job.Level = ctx.Level;
        job.Threads = ctx.Threads;
        job.S3Key = key ?? "";
    }

    /// 阶段三：决定产物落到哪（S3 暂存 / 可续传检测 / 本地目标 / 目标在源内时的暂存）
    /// 返回 true 表示「可续传」，调用方接上传即可
    static bool PrepareSink(Job job, ArchiveCtx ctx, IObjectStore? s3, string? destDir, string? key, string? outFileName)
    {
        if (ctx.ToS3)
        {
            // key 一律是「逻辑 key」（不带 prefix）：前缀只由 S3Config.ObjectKey() 决定，
            // 两个 SDK 各自拼前缀曾导致 archives/archives/ 分裂
            ctx.Key = string.IsNullOrEmpty(key) ? ObjectKey.Parse(ctx.FileName) : s3!.ResolveKey(key);
            ctx.PendingFinal = s3!.LocationPrefix + s3.FullKey(ctx.Key);
            if (!ctx.ToMp && ctx.VolumeMb == 0) return false;      // 纯流式：没有本地暂存

            // 分片 / 分卷必须落本地：分片要按片续传，分卷要知道每卷边界（压缩流无法回放）
            var safe = new string(ctx.Key.Value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Replace('/', '_');
            job.MpDir = Path.Combine(job.Runtime.CacheRoot, "fa-up", safe);
            job.Runtime.Files.CreateDirectory(job.MpDir);

            var hasState = job.Runtime.Files.EnumerateFiles(job.MpDir, "*.upstate").Any()
                           || job.Runtime.Files.FileExists(Path.Combine(job.MpDir, "volstate.json"));
            if (hasState && ctx.VolumeMb > 0)
            {
                var vols = VolumeFiles(job.Runtime.Files, job.MpDir);
                if (vols.Count > 0)
                {
                    job.ResumeVolumes = vols.Select(v => v.path).ToList();
                    job.VolBaseName = vols[0].baseName;
                    ctx.PendingPart = vols[0].path;
                    job.Kind = "archiveS3MpResume";
                    job.Final = ctx.PendingFinal;
                    job.DisplaySource = ctx.SrcFull;
                    job.Runtime.Reporter.Info(I18n.T("e.resumeVolumes", vols.Count));
                    ctx.Resume = true;
                    return true;
                }
                hasState = false;
            }
            else if (hasState)
            {
                var resume = job.Runtime.Files.EnumerateFiles(job.MpDir, "*.tar.zst")
                                      .FirstOrDefault(f => job.Runtime.Files.FileExists(f + ".upstate"));
                if (resume != null)
                {
                    ctx.PendingPart = resume;
                    job.ResumedFile = resume;
                    job.Kind = "archiveS3MpResume";
                    job.Final = ctx.PendingFinal;
                    job.DisplaySource = ctx.SrcFull;
                    job.Runtime.Reporter.Info(I18n.T("e.resumeUpstate"));
                    ctx.Resume = true;
                    return true;
                }
                hasState = false;
            }

            if (!hasState)
            {
                // 干净开始：清掉上次残留，避免新旧混在一起
                try { foreach (var f in job.Runtime.Files.EnumerateFiles(job.MpDir, "*")) job.Runtime.Files.DeleteFile(f); } catch { }
                ctx.PendingPart = Path.Combine(job.MpDir, ctx.FileName);
            }
            return false;
        }

        if (string.IsNullOrEmpty(destDir)) throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.pickDest")));
        job.Runtime.Files.CreateDirectory(destDir);
        var destFull = PathRules.NormalizeDir(destDir);
        ctx.PendingFinal = Path.Combine(destFull, ctx.FileName);
        ctx.Staged = destFull.StartsWith(ctx.SrcFull + "\\", StringComparison.OrdinalIgnoreCase);
        ctx.PendingPart = ctx.Staged
            ? Path.Combine(job.Runtime.CacheRoot, "fa-" + ctx.Stamp, ctx.FileName + ".part")
            : ctx.PendingFinal;
        if (ctx.Staged) job.Runtime.Files.CreateDirectory(Path.GetDirectoryName(ctx.PendingPart)!);
        return false;
    }

    /// 可续传：挂上传收尾与监控，不重新打包
    static void HookupResume(Job job, ArchiveCtx ctx, IObjectStore s3, int partMb, int upThreads)
    {
        job.St.TotalBytes = job.ResumeVolumes != null
            ? job.ResumeVolumes.Sum(f => job.Runtime.Files.FileLength(f))
            : job.Runtime.Files.FileLength(ctx.PendingPart);
        job.Complete = MakeMpComplete(job, s3, ctx.Key, partMb, upThreads, ctx.PendingPart, ctx.PendingFinal, ctx.ToMp);
        AttachMonitor(job, true, false, ctx.PendingPart, ctx.PendingFinal);
    }

    /// 阶段四：tar 参数（单流用；流水只取 --exclude 那几条，来自 .gitignore 过滤出的最外层被忽略路径）
    static void BuildTarArgs(ArchiveCtx ctx, bool includeTopDir)
    {
        ctx.TarArgs = new List<string> { "-cf", "-", "-v" };
        // 清单驱动（--no-recursion -T）时忽略项已从清单里剔除：再塞 --exclude 只会撞命令行长度上限
        foreach (var e in (ctx.Units == null ? (IReadOnlyList<string>)ctx.IgnoredRoots : Array.Empty<string>()))
        {
            var rel = e.Replace('\\', '/');
            if (includeTopDir && !rel.StartsWith(ctx.Leaf + "/")) rel = ctx.Leaf + "/" + rel;
            ctx.TarArgs.Add("--exclude=" + rel);
        }
        ctx.TarWorkDir = includeTopDir ? ctx.Parent : ctx.SrcFull;
        ctx.TarArgs.Add(includeTopDir ? ctx.Leaf : ".");
        ctx.ZstdArgs = new[] { "--no-progress", "-T" + ctx.Threads, "-" + ctx.Level, "-c" };
    }

    /// 阶段五：打开 sink（分卷 writer / 普通文件；纯流式上传没有本地 sink）
    static void OpenPartStream(Job job, ArchiveCtx ctx, IObjectStore? s3)
    {
        job.Final = ctx.PendingFinal;
        job.DisplaySource = ctx.SrcFull;
        job.Runtime.Reporter.Info(I18n.T("e.archiveStart", job.Kind, ctx.SrcFull, ctx.PendingFinal, ctx.Level, ctx.Threads, job.VolumeMb, job.WantManifest));

        if (ctx.VolumeMb > 0) job.Stream.PartVol = new VolumeWriter(job.Runtime.Files, ctx.PendingPart, ctx.VolumeMb * 1024L * 1024L);
        else if (!ctx.ToS3 || ctx.ToMp) job.Stream.Part = job.Runtime.Files.Create(ctx.PendingPart);
        if (job.Stream.PartVol != null) job.Stream.Part = job.Stream.PartVol;
    }

    /// 阶段六：真正干活（车道流水 / 单流三段），并把两端接好
    static void RunPacker(Job job, ArchiveCtx ctx, IObjectStore? s3, int partMb, bool includeTopDir)
    {
        job.PackStartTs = job.Runtime.Clock.GetTimestamp();
        if (ctx.Units != null && job.Stream.Part != null)
        {
            job.Pipe.Dir = Path.Combine(job.Runtime.CacheRoot, "fa-shard-" + ctx.Stamp);
            job.Runtime.Files.CreateDirectory(job.Pipe.Dir);
            CleanStaleShards(job, job.Pipe.Dir);                       // 被 kill 的旧作业留下的临时片
            int lanes = Math.Min(ctx.ShardCount, ctx.Units.Length);
            int compLanes = Math.Clamp(Math.Min(4, ctx.Units.Length), 1, 4);
            job.Runtime.Reporter.Info(I18n.T("e.pipeLanes", lanes, compLanes, ctx.Units.Length));
            job.PlanNote += I18n.T("e.parallelOn", ctx.Units.Length);
            job.Runtime.Reporter.Info(I18n.T("e.parallelStart", ctx.Units.Length, job.Pipe.Dir));
            PackPipeline(job, ctx.Units, ctx.TarWorkDir,
                         ctx.TarArgs.Where(x => x.StartsWith("--exclude=")).ToArray(),
                         includeTopDir ? ctx.Leaf + "\\" : "", lanes, compLanes, ctx.Level, job.Stream.Part,
                         ctx.TotalBytes, ctx.TotalFiles, ctx.EstSec);
            ctx.Pipelined = true;
            return;
        }

        // 单流：tar | zstd | (落盘 / 上传)
        job.Runtime.Reporter.UiLine(I18n.T("ui.streamMode"));
        job.Stream.Zstd = StartZstd(job, ctx.ZstdArgs, null, true, true, true);
        job.Stream.Tar = StartTar(job, ctx.TarArgs, ctx.TarWorkDir, true, true);
        job.Stream.P1 = Copy(job, job.Stream.Tar.StandardOutput, job.Stream.Zstd.StandardInput, true, JobErrorKind.Pipe);
        job.Stream.L1 = Lines(job, job.Stream.Tar.StandardError, "tar-stderr");
        job.Stream.L2 = Lines(job, job.Stream.Zstd.StandardError, "zstd-stderr");

        if (ctx.ToMp || ctx.VolumeMb > 0)
        {
            job.Stream.P2 = Copy(job, job.Stream.Zstd.StandardOutput, job.Stream.Part!, false, JobErrorKind.Pipe, JobErrorKind.OutputIo);
        }
        else if (ctx.ToS3)
        {
            var zout = job.Stream.Zstd.StandardOutput;
            job.Stream.Upload = job.Runtime.Executor.Run(() =>
            {
                // OpenDAL 写流内部走 multipart；成功要 Complete，失败要 Abort，否则留下未完成分片（按 GB 计费）
                var sink = s3!.OpenWrite(ctx.Key, partMb > 0 ? partMb : s3.DefaultPartMb);
                var buf = new byte[1 << 20];
                long total = 0;
                try
                {
                    int n;
                    while ((n = zout.Read(buf, 0, buf.Length)) > 0)
                    {
                        sink.Write(buf, 0, n);
                        total += n;
                        job.St.OutBytes = total;
                    }
                    sink.Flush();
                    sink.Complete();
                }
                catch
                {
                    try { sink.Abort(); } catch { }
                    throw;
                }
                finally { sink.Dispose(); }
            });
        }
        else if (job.Stream.Part != null)
        {
            job.Stream.P2 = Copy(job, job.Stream.Zstd.StandardOutput, job.Stream.Part, false, JobErrorKind.Pipe, JobErrorKind.OutputIo);
        }
    }
}