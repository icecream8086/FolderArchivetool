using System;
using System.Collections.Generic;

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
}
