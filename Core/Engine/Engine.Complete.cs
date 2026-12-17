using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FolderArchiver;

public static partial class Engine
{
    /// 完工判定与收尾：从原来 96 行的 lambda 提出来的具名方法（好读、好测、好改）
    static Func<JobResult> MakeArchiveComplete(Job job, ArchiveCtx ctx, IObjectStore? s3, int partMb, int upThreads)
    {
        return () =>
        {
            if (job.Pipe.Error != null)
                return Fail(job, new JobError(JobErrorKind.ArchiveTool, I18n.T("e.archiveFailed", 1, 0), job.Pipe.Error));

            var res = new JobResult
            {
                Final = job.Final,
                Entries = job.St.Entries > 0 ? job.St.Entries : job.ScannedFiles,
                Seconds = Math.Round(job.St.Elapsed, 1),
                Warnings = job.Warn.ToList(),
            };

            // 流水路径的成败由 PipeTask 判定（进程对象用完即弃，不能再读 ExitCode）
            int rcT = job.Pipe.Task != null ? 0
                    : job.Stream.Tar == null ? 0
                    : (job.Stream.Tar.HasExited ? job.Stream.Tar.ExitCode : -1);
            int rcZ = job.Stream.Zstd == null ? 0 : (job.Stream.Zstd.HasExited ? job.Stream.Zstd.ExitCode : -1);
            if (rcT != 0 || rcZ != 0)
            {
                res.Failure = new JobError(JobErrorKind.ArchiveTool, I18n.T("e.archiveFailed", rcT, rcZ), job.RootFailure());
                if (!ctx.ToS3)
                {
                    try { job.Stream.Part?.Dispose(); if (job.Runtime.Files.FileExists(ctx.PendingPart)) job.Runtime.Files.DeleteFile(ctx.PendingPart); } catch { }
                }
                return res;
            }

            if (ctx.ToMp || (ctx.ToS3 && job.VolumeMb > 0))
            {
                try { job.Stream.Part?.Dispose(); } catch { }
                return MakeMpComplete(job, s3!, ctx.Key, partMb, upThreads, ctx.PendingPart, ctx.PendingFinal, ctx.ToMp)();
            }

            if (ctx.ToS3)
            {
                // 必须等上传真正结束：以前只检查 IsFaulted，CLI 会立刻报“完成”（0 B / 条目 0），
                // 进程随后退出把上传取消掉（对象要么不存在、要么 0 字节）。
                try { job.Stream.Upload?.GetAwaiter().GetResult(); }
                catch (Exception eu) { return Fail(job, new JobError(JobErrorKind.Upload, I18n.T("e.uploadFailed", eu.GetBaseException().Message))); }
                res.Bytes = job.St.OutBytes;
                res.Parts = job.UploadParts;
                res.Ok = true;
                try { res.Manifest = EmitManifest(job, s3, ctx.Key, null); }
                catch (Exception em) { res.Warnings.Add(I18n.T("e.manifestUploadFailed", em.Message)); }
                return res;
            }

            try
            {
                job.Stream.Part?.Dispose();
                return job.VolumeMb > 0
                    ? FinishVolumes(job, res, ctx)
                    : FinishSingleFile(job, res, ctx);
            }
            catch (Exception e2) { res.Failure = new JobError(JobErrorKind.Rename, I18n.T("e.renameFailed", e2.Message)); return res; }
        };
    }

    /// 分卷收尾：搬出暂存、统计、写档案
    static JobResult FinishVolumes(Job job, JobResult res, ArchiveCtx ctx)
    {
        var vols = job.Stream.PartVol!.Files;
        if (vols.Count == 0) { res.Failure = new JobError(JobErrorKind.NoVolumes, I18n.T("e.noVolumes")); return res; }

        var finalVols = new List<string>();
        long total = 0;
        foreach (var v in vols)
        {
            if (ctx.Staged)
            {
                var target = Path.Combine(Path.GetDirectoryName(ctx.PendingFinal)!, Path.GetFileName(v));
                total += job.Runtime.Files.FileLength(v);
                job.Runtime.Files.MoveFile(v, target, true);
                finalVols.Add(target);
            }
            else
            {
                total += job.Runtime.Files.FileLength(v);
                finalVols.Add(v);
            }
        }
        res.Bytes = total;
        res.Final = ctx.PendingFinal + I18n.T("e.volumeSuffix", vols.Count);
        res.Parts = vols.Count;
        res.Volumes = finalVols;
        res.Ok = true;
        try { res.Manifest = EmitManifest(job, null, null, ctx.PendingFinal, finalVols); }
        catch (Exception em) { res.Warnings.Add(I18n.T("e.manifestWriteFailed", em.Message)); }
        return res;
    }

    /// 单文件收尾：暂存改名、写分段信息、写档案
    static JobResult FinishSingleFile(Job job, JobResult res, ArchiveCtx ctx)
    {
        if (ctx.Staged) job.Runtime.Files.MoveFile(ctx.PendingPart, ctx.PendingFinal, true);
        res.Bytes = job.Runtime.Files.FileLength(ctx.PendingFinal);
        res.Ok = true;
        if (job.Seg.Info != null)
        {
            try { Segments.Save(job.Runtime.Files, ctx.PendingFinal, job.Seg.Info); res.Warnings.Add(I18n.T("e.segmentsSaved", Segments.PathFor(ctx.PendingFinal))); }
            catch { }
        }
        try { res.Manifest = EmitManifest(job, null, null, ctx.PendingFinal); }
        catch (Exception em) { res.Warnings.Add(I18n.T("e.manifestWriteFailed", em.Message)); }
        return res;
    }

    static JobResult Fail(Job job, JobError error) => new()
    {
        Ok = false,
        Final = job.Final,
        Seconds = Math.Round(job.St.Elapsed, 1),
        Warnings = job.Warn.ToList(),
        Failure = error,
    };
}