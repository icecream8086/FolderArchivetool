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
    // ---------------- 解包 ----------------
    public static Job StartExtract(ExtractRequest r)
    {
        var archivePath = r.ArchivePath;
        var outDir = r.OutDir;
        var subdir = r.Subdir;
        var stripTop = r.StripTop;
        var s3 = r.Storage;
        ObjectKey key = default;
        var extractMode = r.ExtractMode;
        bool fromS3 = s3 != null;
        var job = new Job { Kind = fromS3 ? "extractS3" : "extract", Runtime = r.Runtime };
        job.St.Clock = r.Runtime.Clock;
        job.St.StartTimestamp = r.Runtime.Clock.GetTimestamp();
        job.St.LastTick = job.St.StartTimestamp;
        var files = r.Runtime.Files;
        if (string.IsNullOrEmpty(outDir)) throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.pickOutDir")));
        files.CreateDirectory(outDir);
        var outFull = PathRules.NormalizeDir(outDir);

        string baseName;
        if (fromS3)
        {
            if (string.IsNullOrEmpty(r.Key)) throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.needKey")));
            key = s3!.ResolveKey(r.Key);
            baseName = Path.GetFileName(key.Value.TrimEnd('/'));
        }
        else
        {
            if (string.IsNullOrEmpty(archivePath)) throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.archiveMissing")));
            archivePath = Volumes.ResolveEntry(files, archivePath);
            if (!files.FileExists(archivePath)) throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.archiveMissing")));
            baseName = Path.GetFileName(archivePath);
            if (Volumes.LooksLikeVolume(baseName)) baseName = Volumes.VolRxRemove(baseName);
        }
        if (baseName.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase)) baseName = baseName[..^8];
        else if (baseName.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)) baseName = baseName[..^4];

        if (subdir) baseName = PathRules.SafeExtractBaseName(baseName);
        string target = subdir ? Path.Combine(outFull, baseName) : outFull;
        job.Final = target;
        job.DisplaySource = fromS3 ? s3!.LocationPrefix + key.Value
                                    : Path.GetFullPath(archivePath ?? "");

        Stream source;
        if (fromS3)
        {
            // 分卷：key 本身不在，就按 key.001/.002/… 探测（HEAD 便宜，不列举）
            var keys = s3!.VolumeKeys(key);
            if (keys.Count > 0)
            {
                var s3Missing = Volumes.Missing(keys.Select(x => x.Value).ToList());
                if (s3Missing.Count > 0)
                    throw new JobException(new JobError(JobErrorKind.InvalidRequest,
                        I18n.T("e.volumeMissing", string.Join(", ", s3Missing.Select(n => "." + n.ToString("000"))))));
                long total = 0;
                foreach (var k in keys)
                {
                    var (st2, len2) = s3!.OpenRead(k);
                    total += len2;
                    st2.Dispose();   // 只取长度，真正读的时候再逐个打开
                }
                source = new ConcatStream(keys.Select(k => (Func<Stream>)(() => s3!.OpenRead(k).stream)).ToList());
                job.Stream.S3Stream = source;
                job.St.TotalBytes = total;
                job.DisplaySource = string.Join(" + ", keys.Select(x => x.Value)) + I18n.T("e.volumeSuffix", keys.Count);
            }
            else
            {
                var (stream, len) = s3!.OpenRead(key);
                job.Stream.S3Stream = stream;
                job.St.TotalBytes = len;
                source = stream;
            }
        }
        else if (Volumes.LooksLikeVolume(archivePath!))
        {
            var set = Volumes.Resolve(files, archivePath!);
            var missing = Volumes.Missing(set);
            if (missing.Count > 0)
                throw new JobException(new JobError(JobErrorKind.InvalidRequest,
                    I18n.T("e.volumeMissing", string.Join(", ", missing.Select(n => "." + n.ToString("000"))))));
            source = new ConcatStream(files, set);
            job.St.TotalBytes = set.Sum(f => files.FileLength(f));
            job.DisplaySource = string.Join(" + ", set.Select(Path.GetFileName)) + I18n.T("e.volumeSuffix", set.Count);
        }
        else
        {
            source = files.OpenRead(archivePath!);
            job.St.TotalBytes = files.FileLength(archivePath!);
        }
        files.CreateDirectory(target);

        var tarArgs = new List<string> { "-xvf", "-", "-C", target };
        if (stripTop) tarArgs.Add("--strip-components=1");

        // 有分段信息（并行打包产生）→ 每段独立解压，段间文件不重叠
        var segInfo = (fromS3 || extractMode == "single") ? null : Segments.Load(files, archivePath!);
        if (segInfo != null && segInfo.Segments.Count > 1)
        {
            job.Kind = "extractParallel";
            job.St.TotalBytes = files.FileLength(archivePath!);
            foreach (var seg in segInfo.Segments)
            {
                var z = StartZstd(job, new[] { "--no-progress", "-dc", "-q" }, null, true, true, true);
                var t = StartTar(job, tarArgs, null, false, true, true);
                job.Seg.Zstds.Add(z);
                job.Seg.Tars.Add(t);

                var off = seg.Offset; var len = seg.Length;
                var pumpIn = job.Runtime.Executor.StartThread(() =>
                {
                    void Fail(JobErrorKind kind, Exception ex)
                    {
                        var err = new JobError(kind, "pipe: " + ex.Message);
                        job.RecordFailure(err);
                        lock (job.Warn) job.Warn.Add(err.Message);
                    }
                    try
                    {
                        using var fs = files.Open(archivePath!, FileMode.Open, FileAccess.Read, FileShare.Read);
                        fs.Seek(off, SeekOrigin.Begin);
                        var buf = new byte[1 << 20];
                        long left = len;
                        while (left > 0)
                        {
                            int n;
                            try { n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left)); }
                            catch (Exception ex) { Fail(JobErrorKind.InputIo, ex); break; }
                            if (n <= 0) break;
                            try { z.StandardInput.Write(buf, 0, n); }
                            catch (Exception ex) { Fail(JobErrorKind.Pipe, ex); break; }
                            left -= n;
                        }
                        try { z.StandardInput.Flush(); z.StandardInput.Close(); } catch { }
                    }
                    catch (Exception ex)
                    {
                        Fail(JobErrorKind.InputIo, ex);
                    }
                }, "fa-extract-pump");
                job.Seg.Threads.Add(pumpIn);

                var pumpMid = Copy(job, z.StandardOutput, new TailEofStream(t.StandardInput), true, JobErrorKind.Pipe);
                job.Seg.Threads.Add(pumpMid);
                job.Seg.Threads.Add(Lines(job, t.StandardError, "seg-tar-stderr"));
                job.Seg.Threads.Add(Lines(job, z.StandardError, "seg-zstd-stderr"));
            }

            job.Complete = () =>
            {
                var res = new JobResult { Final = target, Entries = job.St.Entries, Seconds = Math.Round(job.St.Elapsed, 1), Warnings = job.Warn.ToList() };
                res.Bytes = job.St.SrcBytes;
                int bad = job.Seg.Tars.Count(x => !x.HasExited || x.ExitCode != 0) + job.Seg.Zstds.Count(x => !x.HasExited || x.ExitCode != 0);
                if (bad > 0)
                {
                    var tb = job.Seg.Tars.Select((x, i) => i + ":" + (x.HasExited ? x.ExitCode : -99)).Where(s => !s.EndsWith(":0"));
                    var zb = job.Seg.Zstds.Select((x, i) => i + ":" + (x.HasExited ? x.ExitCode : -99)).Where(s => !s.EndsWith(":0"));
                    job.Runtime.Reporter.Warn("段诊断 tar[" + string.Join(",", tb) + "] zstd[" + string.Join(",", zb) + "]");
                }
                if (bad > 0) res.Failure = new JobError(JobErrorKind.Segments, I18n.T("e.segFailed", bad), job.RootFailure());
                else res.Ok = true;
                return res;
            };
            AttachMonitor(job, false, false, null, target);
            return job;
        }
        job.Stream.Tar = StartTar(job, tarArgs, null, false, true, true);
        job.Stream.Zstd = StartZstd(job, new[] { "--no-progress", "-dc" }, null, true, true, true);

        job.Stream.P1 = Copy(job, source, job.Stream.Zstd.StandardInput, true, fromS3 ? JobErrorKind.Storage : JobErrorKind.InputIo);
        job.Stream.P2 = Copy(job, job.Stream.Zstd.StandardOutput, job.Stream.Tar.StandardInput, false, JobErrorKind.Pipe);
        job.Stream.L1 = Lines(job, job.Stream.Tar.StandardError, "tar-stderr");
        job.Stream.L2 = Lines(job, job.Stream.Zstd.StandardError, "zstd-stderr");

        job.Complete = () =>
        {
            var res = new JobResult
            {
                Final = target,
                Seconds = Math.Round(job.St.Elapsed, 1),
                Warnings = job.Warn.ToList()
            };
            int rcT = job.Stream.Tar.HasExited ? job.Stream.Tar.ExitCode : -1;
            int rcZ = job.Stream.Zstd.HasExited ? job.Stream.Zstd.ExitCode : -1;
            if (rcT != 0 || rcZ != 0)
            {
                res.Failure = new JobError(JobErrorKind.ExtractTool, I18n.T("e.extractFailed", rcZ, rcT), job.RootFailure());
                if (subdir) { try { if (files.DirectoryExists(target)) files.DeleteDirectory(target, true); } catch { } }
                return res;
            }
            var stats = TreeStats(files, target);
            res.Bytes = stats.bytes;
            res.Entries = stats.files;
            res.Ok = true;
            return res;
        };

        AttachMonitor(job, false, false, null, null);
        return job;
    }

    public static (long files, long bytes) TreeStats(IFileSystem fs, string path)
    {
        long fileCount = 0, bytes = 0;
        try
        {
            foreach (var e in fs.EnumerateTree(path, ignoreInaccessible: true))
            {
                if (e.IsDirectory) continue;
                fileCount++;
                bytes += e.Length;
            }
        }
        catch { }
        return (fileCount, bytes);
    }

}