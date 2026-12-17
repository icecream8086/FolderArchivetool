using System.Collections.Generic;

namespace FolderArchiver;

/// UI/CLI 与引擎之间的唯一契约：一次归档请求。
/// 以前这条契约是 StartArchive 的 19 个参数 + 调用方 10 来个字段，加一个选项要改三处。
public sealed record ArchiveRequest
{
    public required EngineRuntime Runtime { get; init; }
    public string Source { get; init; } = "";
    public string? DestDir { get; init; }                 // null = 上传到对象存储
    public int Level { get; init; } = 3;                  // <0 = 自动
    public int Threads { get; init; }                     // 0 = 全部核心
    public string? GitIgnorePath { get; init; }           // 排除规则唯一来源：.gitignore（自定义模式已移除）
    public IObjectStore? Storage { get; init; }
    public string? Key { get; init; }
    public int PartMb { get; init; }
    public bool Multipart { get; init; }
    public int UpThreads { get; init; } = 4;
    public string? OutFileName { get; init; }
    public int VolumeMb { get; init; }
    public bool Manifest { get; init; }
    public string? ManifestFormat { get; init; }
    public bool IncludeTopDir { get; init; }
    public int Shards { get; init; }
    public string Pack { get; init; } = "single";
}

/// 一次解包请求（本地归档 / 对象存储 key 二选一）。
public sealed record ExtractRequest
{
    public required EngineRuntime Runtime { get; init; }
    public string? ArchivePath { get; init; }
    public string OutDir { get; init; } = "";
    public bool Subdir { get; init; }
    public bool StripTop { get; init; }
    public IObjectStore? Storage { get; init; }
    public string? Key { get; init; }
    public string ExtractMode { get; init; } = "auto";   // single | parallel | auto
}
