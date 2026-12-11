using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MAB.DotIgnore;

namespace FolderArchiver;

/// 读 .gitignore 里的排除规则（MAB.DotIgnore 解析），转成 tar 能用的模式
public static class GitIgnoreSupport
{
    public sealed class Result
    {
        public List<string> Patterns = new();
        public List<string> Warnings = new();
        public int Rules;
        public string File = "";
        public override string ToString() => $"{Path.GetFileName(File)} · {Rules} 条规则 → {Patterns.Count} 个排除模式";
    }

    public static string DefaultPath(string srcDir) => Path.Combine(srcDir, ".gitignore");

    public static Result Load(string gitignorePath)
    {
        var r = new Result { File = gitignorePath };
        if (string.IsNullOrWhiteSpace(gitignorePath) || !File.Exists(gitignorePath))
        {
            r.Warnings.Add("没找到 .gitignore：" + gitignorePath);
            return r;
        }

        IgnoreList list;
        try { list = new IgnoreList(gitignorePath, MatchFlags.NONE); }
        catch (Exception ex) { r.Warnings.Add("解析失败：" + ex.Message); return r; }

        foreach (var rule in list.Rules)
        {
            var raw = (rule.OriginalPattern ?? "").Trim();
            if (raw.Length == 0 || raw.StartsWith("#")) continue;
            r.Rules++;
            if (raw.StartsWith("!"))
            {
                r.Warnings.Add("跳过取反规则（tar --exclude 不支持）：" + raw);
                continue;
            }
            var p = raw.TrimStart('/').TrimEnd('/');
            if (p.Length == 0) continue;
            if (!r.Patterns.Contains(p)) r.Patterns.Add(p);
        }
        return r;
    }

    /// 给定相对路径判断是否被忽略（留给以后做“文件级过滤”用）
    public static Func<string, bool, bool> Matcher(string gitignorePath)
    {
        try
        {
            var list = new IgnoreList(gitignorePath, MatchFlags.NONE);
            return (rel, isDir) =>
            {
                try { return list.IsIgnored(rel.Replace('\\', '/'), isDir); } catch { return false; }
            };
        }
        catch { return (_, _) => false; }
    }
}
