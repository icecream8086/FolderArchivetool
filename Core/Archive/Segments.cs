using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace FolderArchiver;

/// 分段元数据：并行打包时每个 tar 段在 .tar.zst 里的字节区间
/// 单独存成 <archive>.segments.json —— 归档本身仍是标准 tar.zst，丢了它只是退回串行解包
public sealed class SegmentsInfo
{
    public string Tool { get; set; } = "FolderArchiver";
    public string Version { get; set; } = "1";
    public string Created { get; set; } = "";
    public long TotalBytes { get; set; }
    public List<Segment> Segments { get; set; } = new();

    public sealed class Segment
    {
        public long Offset { get; set; }
        public long Length { get; set; }
        public long Files { get; set; }
    }
}

public static class Segments
{
    public static string PathFor(string archivePath)
    {
        var n = Volumes.LooksLikeVolume(archivePath) ? Volumes.VolRxRemove(archivePath) : archivePath;
        return n + ".segments.json";
    }

    public static void Save(IFileSystem fs, string archivePath, SegmentsInfo info)
    {
        try
        {
            info.Created = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
            fs.WriteAllText(PathFor(archivePath), JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch { }
    }

    public static SegmentsInfo? Load(IFileSystem fs, string archivePath)
    {
        try
        {
            var p = PathFor(archivePath);
            if (!fs.FileExists(p)) return null;
            var info = JsonSerializer.Deserialize<SegmentsInfo>(fs.ReadAllText(p));
            return info?.Segments.Count > 1 ? info : null;
        }
        catch { return null; }
    }

    public static string ToJson(SegmentsInfo info) => JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true });
}