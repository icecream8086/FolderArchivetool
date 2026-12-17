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
    /// 目录里已有的卷：name.tar.zst.001 / .002 …
    static List<(int idx, string path, string baseName)> VolumeFiles(IFileSystem fs, string dir)
    {
        var list = new List<(int, string, string)>();
        foreach (var f in fs.EnumerateFiles(dir, "*"))
        {
            var name = Path.GetFileName(f);
            if (name.EndsWith(".upstate", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith("volstate.json", StringComparison.OrdinalIgnoreCase)) continue;
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*\.tar\.zst)\.(\d{3,})$");
            if (!m.Success) continue;
            list.Add((int.Parse(m.Groups[2].Value), f, m.Groups[1].Value));
        }
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return list;
    }

    static HashSet<string> LoadDone(IFileSystem fs, string path)
    {
        try
        {
            if (fs.FileExists(path))
                return new HashSet<string>(System.Text.Json.JsonSerializer.Deserialize<List<string>>(fs.ReadAllText(path)) ?? new List<string>());
        }
        catch { }
        return new HashSet<string>();
    }

    static void SaveDone(IFileSystem fs, string path, HashSet<string> done)
    {
        try { fs.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(done.ToList())); } catch { }
    }

    /// 档案只从一个入口出：本地写文件、S3 写对象，格式由 job.MfFormat 决定
    static string EmitManifest(Job job, IObjectStore? s3, ObjectKey? key, string? localBase,
                               IReadOnlyList<string>? localVolumes = null, IReadOnlyList<ObjectKey>? s3VolumeKeys = null)
    {
        if (!job.WantManifest) return "";

        var m = Manifest.Create(job.Runtime.Files, job.SrcFull, localBase ?? Path.GetFileName(key?.Value ?? ""), job.St.OutBytes, job.St.Entries,
            job.Level, job.Threads, job.IgnoredRoots, job.VolumeMb, localVolumes);

        if (s3VolumeKeys != null && s3 != null)
        {
            m.Archive.VolumeList.Clear();
            m.Archive.Volumes = s3VolumeKeys.Count;
            foreach (var vk in s3VolumeKeys)
                m.Archive.VolumeList.Add(new VolumePart { Name = s3.LocationPrefix + s3.FullKey(vk) });
        }

        var made = new List<string>();
        var utf8 = new System.Text.UTF8Encoding(false);

        void Emit(string ext, string body)
        {
            if (localBase != null)
            {
                var p = (Volumes.LooksLikeVolume(localBase) ? Volumes.VolRxRemove(localBase) : localBase) + ext;
                job.Runtime.Files.WriteAllText(p, body, utf8);
                made.Add(p);
            }
            else if (s3 != null && key is { } ok)
            {
                var mk = ObjectKey.Parse(ok.Value + ext);
                var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                using var w = s3.OpenWrite(mk, 0);
                w.Write(bytes, 0, bytes.Length);
                w.Flush();
                w.Complete();
                made.Add(s3.LocationPrefix + s3.FullKey(mk));
            }
        }

        if (job.MfFormat is ManifestFormat.Txt or ManifestFormat.Both) Emit(".manifest.txt", Manifest.ToText(m));
        if (job.MfFormat is ManifestFormat.Json or ManifestFormat.Both) Emit(".manifest.json", Manifest.ToJson(m));
        return string.Join(" | ", made);
    }

    /// 分片/分卷上传的收尾：单对象走 multipart，分卷则逐卷上传（key.001、key.002…）
    /// 归档收尾（对象存储分支）：分卷逐个传 / 整文件传。
    /// 以前是一个 125 行的闭包，三种收尾（分卷 / 分片 / 单文件）挤在一起。
    static Func<JobResult> MakeMpComplete(Job job, IObjectStore s3, ObjectKey key, int partMb, int upThreads,
                                          string pendingPart, string pendingFinal, bool useMultipart)
    {
        return () =>
        {
            var res = NewResult(job, pendingFinal);
            if (StreamsFailed(job, res)) return res;

            int size = partMb > 0 ? partMb : s3.DefaultPartMb;
            var vols = job.Stream.PartVol?.Files ?? job.ResumeVolumes;
            try
            {
                return vols is { Count: > 0 }
                    ? UploadVolumes(job, s3, key, size, upThreads, useMultipart, vols, pendingFinal, res)
                    : UploadWholeFile(job, s3, key, size, upThreads, useMultipart, pendingPart, res);
            }
            catch (OperationCanceledException)
            {
                res.Failure = new JobError(JobErrorKind.Cancelled, I18n.T("e.cancelledResumable"));
                return res;
            }
            catch (Exception e3)
            {
                res.Failure = new JobError(JobErrorKind.Upload,
                    I18n.T("e.uploadFailedResume", e3.Message, pendingPart) + Environment.NewLine + "临时文件：" + pendingPart);
                return res;
            }
        };
    }

    static JobResult NewResult(Job job, string final) => new()
    {
        Final = final,
        Entries = job.St.Entries > 0 ? job.St.Entries : job.ScannedFiles,
        Seconds = Math.Round(job.St.Elapsed, 1),
        Warnings = job.Warn.ToList(),
    };

    /// tar / zstd 退出码检查（只对单流有意义；流水路径由 Pipe.Error 判定）
    static bool StreamsFailed(Job job, JobResult res)
    {
        if (job.Stream.Tar == null && job.Stream.Zstd == null) return false;
        int rcT = job.Stream.Tar == null ? 0 : (job.Stream.Tar.HasExited ? job.Stream.Tar.ExitCode : -1);
        int rcZ = job.Stream.Zstd == null ? 0 : (job.Stream.Zstd.HasExited ? job.Stream.Zstd.ExitCode : -1);
        if (rcT == 0 && rcZ == 0) return false;
        res.Failure = new JobError(JobErrorKind.ArchiveTool, I18n.T("e.archiveFailed", rcT, rcZ), job.RootFailure());
        return true;
    }

    /// 分卷上云：每卷一个对象（key.001/.002…），传完立刻删本地卷；已传过的按 volstate.json 跳过
    static JobResult UploadVolumes(Job job, IObjectStore s3, ObjectKey key, int size, int upThreads, bool useMultipart,
                                   IReadOnlyList<string> vols, string pendingFinal, JobResult res)
    {
        var statePath = Path.Combine(job.MpDir ?? Path.GetTempPath(), "volstate.json");
        var done = LoadDone(job.Runtime.Files, statePath);
        var madeKeys = new List<ObjectKey>();
        long total = 0;

        for (int i = 0; i < vols.Count; i++)
        {
            var vol = vols[i];
            // 卷号取自文件名后缀（续传时列表可能从 .003 开始，不能用循环下标）
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(vol), @"\.(\d{3,})$");
            int volNo = m.Success ? int.Parse(m.Groups[1].Value) : i + 1;
            var vk = key.Append("." + volNo.ToString("000"));

            if (done.Contains(vk.Value))
            {
                try { job.Runtime.Files.DeleteFile(vol); } catch { }      // 之前已传成功，清理本地卷即可
                madeKeys.Add(vk);
                continue;
            }
            total += SendObject(job, s3, vol, vk, size, upThreads, useMultipart, total);
            madeKeys.Add(vk);
            done.Add(vk.Value);
            SaveDone(job.Runtime.Files, statePath, done);
            try { job.Runtime.Files.DeleteFile(vol); } catch { }
        }

        res.Bytes = total;
        res.Parts = madeKeys.Count;
        res.Final = pendingFinal + I18n.T("e.volumeSuffix", madeKeys.Count);
        res.Ok = true;
        try { res.Manifest = EmitManifest(job, s3, key, null, null, madeKeys); }
        catch (Exception em) { res.Warnings.Add(I18n.T("e.manifestUploadFailed", em.Message)); }
        try { if (job.MpDir != null && job.Runtime.Files.DirectoryExists(job.MpDir)) job.Runtime.Files.DeleteDirectory(job.MpDir, true); } catch { }
        return res;
    }

    /// 整文件上云（分片上传）。非分片模式走到这里说明路径不对，直接报错。
    static JobResult UploadWholeFile(Job job, IObjectStore s3, ObjectKey key, int size, int upThreads, bool useMultipart,
                                     string pendingPart, JobResult res)
    {
        if (!useMultipart)
        {
            res.Failure = new JobError(JobErrorKind.BadPath, I18n.T("e.badPath"));
            return res;
        }
        res.Bytes = SendObject(job, s3, pendingPart, key, size, upThreads, true, 0);
        res.Parts = job.UploadParts;
        res.Ok = true;
        try { job.Runtime.Files.DeleteFile(pendingPart); } catch { }
        try
        {
            if (job.MpDir != null && job.Runtime.Files.DirectoryExists(job.MpDir) && !job.Runtime.Files.EnumerateFileSystemEntries(job.MpDir).Any())
                job.Runtime.Files.DeleteDirectory(job.MpDir, false);
        }
        catch { }
        try { res.Manifest = EmitManifest(job, s3, key, null); }
        catch (Exception em) { res.Warnings.Add(I18n.T("e.manifestUploadFailed", em.Message)); }
        return res;
    }

    /// 把一个本地文件传成一个对象（分片上传 或 OpenDAL 流），返回字节数；进度按 offsetBase 累加
    static long SendObject(Job job, IObjectStore s3, string localPath, ObjectKey objectKey, int partMb, int upThreads,
                           bool multipart, long offsetBase)
    {
        if (multipart)
        {
            var (bytes, _) = s3.UploadMultipart(localPath, objectKey, partMb, Math.Max(1, upThreads),
                (b, n) => { job.UploadParts = n; job.St.OutBytes = offsetBase + b; }, job.Token);
            return bytes;
        }

        using var src = job.Runtime.Files.OpenRead(localPath);
        using var sink = s3.OpenWrite(objectKey, partMb);
        var buf = new byte[1 << 20];
        long sent = 0;
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            sink.Write(buf, 0, n);
            sent += n;
            job.St.OutBytes = offsetBase + sent;
        }
        sink.Flush();
        sink.Complete();
        return sent;
    }
}