using System;
using System.IO;

namespace FolderArchiver;

/// 交互层路径文本助手：统一用 PathRules.NormalizeDir，避免 TrimEnd('\\') 在根目录/正斜杠上出错。
public static class PathText
{
    public static string ParentDir(string? path)
    {
        var p = (path ?? "").Trim();
        if (p.Length == 0) return "";
        try
        {
            var norm = PathRules.NormalizeDir(p);
            var root = Path.GetPathRoot(norm) ?? "";
            if (norm.Length <= root.Length) return "";
            return Path.GetDirectoryName(norm) ?? "";
        }
        catch { return ""; }
    }

    /// 规范化目录（盘符/UNC 根保留）；空或非法路径保持原值，让引擎照常报错
    public static string NormalizeDirOrSelf(string? path)
    {
        var p = (path ?? "").Trim();
        if (p.Length == 0) return "";
        try { return PathRules.NormalizeDir(p); } catch { return p; }
    }

    public static string Leaf(string? path)
    {
        var p = (path ?? "").Trim();
        if (p.Length == 0) return "";
        try { return Path.GetFileName(PathRules.NormalizeDir(p)); }
        catch { return Path.GetFileName(p.TrimEnd('\\', '/')); }
    }
}