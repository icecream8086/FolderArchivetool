using System;

namespace FolderArchiver;

/// 归档页表单快照（不含 WinForms 控件）。
public sealed record ArchiveFormInput
{
    public string Source { get; init; } = "";
    public string Destination { get; init; } = "";
    public int Level { get; init; } = 3;
    public int Threads { get; init; }
    public string? GitIgnorePath { get; init; }
    public string? OutFileName { get; init; }
    public int VolumeMb { get; init; }
    public bool Manifest { get; init; }
    public string? ManifestFormat { get; init; }
    public bool IncludeTopDir { get; init; }
    public string Pack { get; init; } = "single";
}
public sealed record ArchiveStartPlan(ArchiveRequest Request, string Destination);

public sealed record ExtractFormInput
{
    public string ArchivePath { get; init; } = "";
    public string OutDir { get; init; } = "";
    public bool Subdir { get; init; }
    public string ExtractMode { get; init; } = "auto";
}
public sealed record ExtractStartPlan(ExtractRequest Request, string OutDir, bool StripTop);

public sealed record BackupFormInput
{
    public string Source { get; init; } = "";
    public string Key { get; init; } = "";
    public string Prefix { get; init; } = "";
    public string? GitIgnorePath { get; init; }
    public int Level { get; init; } = 3;
    public int Threads { get; init; }
    public bool Multipart { get; init; }
    public int PartMb { get; init; }
    public int UpThreads { get; init; } = 4;
    public bool Manifest { get; init; }
    public string? ManifestFormat { get; init; }
    public int VolumeMb { get; init; }
    public string Pack { get; init; } = "single";
}
public sealed record BackupStartPlan(ArchiveRequest Request, string Key);

public sealed record RestoreFormInput
{
    public string Key { get; init; } = "";
    public string OutDir { get; init; } = "";
    public bool Subdir { get; init; }
    public string ExtractMode { get; init; } = "auto";
}
public sealed record RestoreStartPlan(ExtractRequest Request);

/// 交互层 → 引擎请求的纯构建器：不碰控件、settings 文件或真实时钟。
public static class JobRequestBuilder
{
    public static ArchiveStartPlan BuildArchive(ArchiveFormInput f, EngineRuntime runtime)
    {
        var src = PathText.NormalizeDirOrSelf(f.Source);
        var dst = (f.Destination ?? "").Trim();
        if (dst.Length == 0 && src.Length > 0) dst = PathText.ParentDir(src);
        var req = new ArchiveRequest
        {
            Runtime = runtime, Source = src, DestDir = dst, Level = f.Level, Threads = f.Threads,
            GitIgnorePath = f.GitIgnorePath, OutFileName = f.OutFileName, VolumeMb = f.VolumeMb,
            Manifest = f.Manifest, ManifestFormat = f.ManifestFormat, IncludeTopDir = f.IncludeTopDir, Pack = f.Pack,
        };
        return new ArchiveStartPlan(req, dst);
    }

    public static ExtractStartPlan BuildExtract(ExtractFormInput f, EngineRuntime runtime)
    {
        var arc = (f.ArchivePath ?? "").Trim();
        var outDir = (f.OutDir ?? "").Trim();
        if (outDir.Length == 0 && arc.Length > 0) outDir = PathText.ParentDir(arc);
        bool strip = false;
        if (f.Subdir && arc.Length > 0) strip = Engine.HasTopLevel(runtime.Tools, arc);
        var req = new ExtractRequest
        {
            Runtime = runtime, ArchivePath = arc, OutDir = outDir, Subdir = f.Subdir, StripTop = strip, ExtractMode = f.ExtractMode,
        };
        return new ExtractStartPlan(req, outDir, strip);
    }

    public static BackupStartPlan BuildBackup(BackupFormInput f, EngineRuntime runtime, IObjectStore store)
    {
        var src = PathText.NormalizeDirOrSelf(f.Source);
        var key = (f.Key ?? "").Trim().TrimStart('/');
        if (key.Length == 0)
        {
            var leaf = PathText.Leaf(src);
            if (leaf.Length == 0) leaf = "archive";
            var pfx = (f.Prefix ?? "").Trim().Trim('/', '\\');
            key = (pfx.Length > 0 ? pfx + "/" : "") + leaf + "_" + runtime.Clock.GetLocalNow().DateTime.ToString("yyyyMMdd_HHmmss") + ".tar.zst";
        }
        var req = new ArchiveRequest
        {
            Runtime = runtime, Source = src, Level = f.Level, Threads = f.Threads, GitIgnorePath = f.GitIgnorePath,
            Storage = store, Key = key, PartMb = f.PartMb, Multipart = f.Multipart, UpThreads = f.UpThreads,
            Manifest = f.Manifest, ManifestFormat = f.ManifestFormat, VolumeMb = f.VolumeMb, Pack = f.Pack,
        };
        return new BackupStartPlan(req, key);
    }

    public static RestoreStartPlan BuildRestore(RestoreFormInput f, EngineRuntime runtime, IObjectStore store)
    {
        var key = (f.Key ?? "").Trim().TrimStart('/');
        if (key.Length == 0) throw new InvalidOperationException(I18n.T("lbl.key"));
        var outDir = (f.OutDir ?? "").Trim();
        if (outDir.Length == 0) throw new InvalidOperationException(I18n.T("lbl.restoreTo"));
        var req = new ExtractRequest
        {
            Runtime = runtime, OutDir = outDir, Subdir = f.Subdir, StripTop = f.Subdir, Storage = store, Key = key, ExtractMode = f.ExtractMode,
        };
        return new RestoreStartPlan(req);
    }
}
