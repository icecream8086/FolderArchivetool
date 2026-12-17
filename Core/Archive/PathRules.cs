using System;
using System.Collections.Generic;
using System.IO;

namespace FolderArchiver;

/// 路径匹配的小规则集（唯一出处，避免各处各写一份 StartsWith）
public static class PathRules
{
    /// rel 是否等于 root 或位于 root 之下（按 **路径段** 判断）。
    /// 例：root="bin" 命中 "bin" / "bin/a.dll"，但**不**命中 "binary.txt"。
    public static bool UnderRoot(string rel, string root)
    {
        if (string.IsNullOrEmpty(rel) || string.IsNullOrEmpty(root)) return false;
        rel = rel.Replace('\\', '/');
        root = root.Replace('\\', '/').TrimEnd('/');
        if (rel.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        return rel.Length > root.Length
            && rel[root.Length] == '/'
            && rel.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    public static bool UnderAnyRoot(string rel, IReadOnlyList<string>? roots)
    {
        if (roots == null) return false;
        for (int i = 0; i < roots.Count; i++) if (UnderRoot(rel, roots[i])) return true;
        return false;
    }

    /// 规范目录：去尾部斜杠，但盘符/UNC 根（C:\）保留，避免 TrimEnd 后变成相对盘符路径 C:
    public static string NormalizeDir(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    /// 解包顶层目录名只能是单个安全路径段（拒绝空、.、..、非法文件名字符）
    public static string SafeExtractBaseName(string? baseName)
    {
        var b = baseName ?? "";
        if (b.Length == 0 || b == "." || b == ".." || b.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.badArchiveName", b)));
        return b;
    }
}
