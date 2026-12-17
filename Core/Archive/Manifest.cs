using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FolderArchiver;

public enum ManifestFormat { Txt, Json, Both }

/// 归档档案（包信息）：压缩比、原始大小、哈希、分卷明细……
public sealed class ArchiveManifest
{
    public string Tool { get; set; } = "FolderArchiver";
    public string Version { get; set; } = "1.0";
    public string Created { get; set; } = "";
    public string Source { get; set; } = "";
    public long SourceBytes { get; set; }
    public int SourceFiles { get; set; }
    public ArchivePart Archive { get; set; } = new();
    public ManifestOptions Options { get; set; } = new();
    public List<ManifestFile> Files { get; set; } = new();
    public bool Truncated { get; set; }

    [JsonIgnore] public double Ratio => SourceBytes > 0 ? (double)Archive.Bytes / SourceBytes : 0;
    [JsonIgnore] public double RatioPercent => Ratio * 100.0;
}

public sealed class ArchivePart
{
    public string File { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
    public long Entries { get; set; }
    public int Volumes { get; set; }
    public int VolumeMb { get; set; }
    public List<VolumePart> VolumeList { get; set; } = new();
}

public sealed class VolumePart
{
    public string Name { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class ManifestOptions
{
    public int Level { get; set; }
    public int Threads { get; set; }
    public List<string> Excludes { get; set; } = new();
}

public sealed class ManifestFile
{
    [JsonPropertyName("p")] public string Path { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("mtime")] public string MTime { get; set; } = "";
}

public static class Manifest
{
    public const int MaxFiles = 200_000;

    public static string Sha256(IFileSystem fileSystem, string path)
    {
        try
        {
            using var fs = fileSystem.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
        }
        catch { return ""; }
    }

    public static (List<ManifestFile> files, bool truncated, long bytes) Scan(IFileSystem fileSystem, string root, IReadOnlyList<string> ignores)
    {
        var list = new List<ManifestFile>();
        long total = 0;
        bool trunc = false;
        try
        {
            foreach (var f in fileSystem.EnumerateTree(root, ignoreInaccessible: true))
            {
                if (f.IsDirectory) continue;
                var rel = Path.GetRelativePath(root, f.FullName);
                if (PathRules.UnderAnyRoot(rel, ignores)) continue;   // 按路径段匹配："bin" 不该吃掉 "binary.txt"
                total += f.Length;
                if (list.Count >= MaxFiles) { trunc = true; continue; }
                list.Add(new ManifestFile { Path = rel.Replace('\\', '/'), Size = f.Length, MTime = f.LastWriteTimeUtc.ToString("O") });
            }
        }
        catch { }
        list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return (list, trunc, total);
    }

    public static ArchiveManifest Create(IFileSystem fileSystem, string src, string archiveFile, long bytes, long entries,
                                         int level, int threads, IReadOnlyList<string> ignores, int volumeMb, IReadOnlyList<string>? volumes)
    {
        var m = new ArchiveManifest
        {
            Created = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
            Source = src,
            Archive = new ArchivePart
            {
                File = Path.GetFileName(archiveFile),
                Bytes = bytes,
                Entries = entries,
                VolumeMb = volumeMb,
                Volumes = volumes?.Count ?? 0,
            },
            Options = new ManifestOptions { Level = level, Threads = threads, Excludes = (ignores ?? Array.Empty<string>()).ToList() }
        };

        if (volumes != null && volumes.Count > 0)
        {
            foreach (var v in volumes)
            {
                if (!fileSystem.FileExists(v)) continue;
                m.Archive.VolumeList.Add(new VolumePart { Name = Path.GetFileName(v), Bytes = fileSystem.FileLength(v), Sha256 = Sha256(fileSystem, v) });
            }
            m.Archive.Bytes = m.Archive.VolumeList.Sum(v => v.Bytes);
        }
        else if (fileSystem.FileExists(archiveFile))
        {
            m.Archive.Sha256 = Sha256(fileSystem, archiveFile);
        }

        var (files, trunc, total) = Scan(fileSystem, src, ignores ?? Array.Empty<string>());
        m.Files = files;
        m.Truncated = trunc;
        m.SourceFiles = files.Count;
        m.SourceBytes = total;
        return m;
    }

    public static string ToJson(ArchiveManifest m) => JsonSerializer.Serialize(m, new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    static string Size(long n) =>
        n >= 1L << 30 ? $"{n / 1073741824.0:N2} GiB" :
        n >= 1 << 20 ? $"{n / 1048576.0:N1} MiB" :
        n >= 1024 ? $"{n / 1024.0:N0} KiB" : $"{n} B";

    public static string ToText(ArchiveManifest m, int maxListedFiles = 200)
    {
        var sb = new StringBuilder();
        sb.AppendLine("FolderArchiver 归档档案 / package info");
        sb.AppendLine(new string('=', 46));
        sb.AppendLine("生成时间 : " + m.Created);
        sb.AppendLine("源目录   : " + m.Source);
        sb.AppendLine("归档文件 : " + m.Archive.File);
        sb.AppendLine();
        sb.AppendLine("原始大小 : " + Size(m.SourceBytes) + "   （" + m.SourceFiles + " 个文件" + (m.Truncated ? "，清单已截断" : "") + "）");
        sb.AppendLine("归档大小 : " + Size(m.Archive.Bytes));
        sb.AppendLine("压缩比   : " + (m.Ratio > 0 ? $"{m.RatioPercent:N1}%  （原始/归档 ≈ {(m.Ratio > 0 ? 1 / m.Ratio : 0):N2} : 1）" : "—"));
        sb.AppendLine("tar 条目 : " + m.Archive.Entries);
        sb.AppendLine("压缩级别 : " + m.Options.Level + "    线程: " + (m.Options.Threads == 0 ? "全部核心" : m.Options.Threads.ToString()));
        sb.AppendLine("排除项   : " + (m.Options.Excludes.Count == 0 ? "（无）" : string.Join(", ", m.Options.Excludes)));
        sb.AppendLine();

        if (m.Archive.VolumeList.Count > 0)
        {
            sb.AppendLine("分卷 : " + m.Archive.Volumes + " 卷 × " + m.Archive.VolumeMb + " MiB");
            foreach (var v in m.Archive.VolumeList)
                sb.AppendLine("  " + v.Name + "  " + Size(v.Bytes) + "  sha256:" + v.Sha256);
        }
        else
        {
            sb.AppendLine("SHA256 : " + m.Archive.Sha256);
        }

        sb.AppendLine();
        sb.AppendLine("文件清单（" + m.Files.Count + " 条" + (m.Files.Count > maxListedFiles ? "，仅列前 " + maxListedFiles : "") + "）：");
        foreach (var f in m.Files.Take(maxListedFiles))
            sb.AppendLine("  " + f.Size.ToString().PadLeft(12) + "  " + f.Path);
        if (m.Files.Count > maxListedFiles) sb.AppendLine("  …（其余 " + (m.Files.Count - maxListedFiles) + " 条见 JSON 档案）");
        return sb.ToString();
    }

    public static string ManifestPath(string archivePath, ManifestFormat fmt)
    {
        var n = Volumes.LooksLikeVolume(archivePath) ? Volumes.VolRxRemove(archivePath) : archivePath;
        return n + (fmt == ManifestFormat.Json ? ".manifest.json" : ".manifest.txt");
    }
}