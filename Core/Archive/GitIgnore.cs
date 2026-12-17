using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MAB.DotIgnore;

namespace FolderArchiver;

/// 排除规则**只支持 .gitignore**（不再有自定义模式）：
///  - 语义完全交给 MAB.DotIgnore（轮子）：`!` 取反、目录限定 `dir/`、锚定 `/x`、`**` 都按规范来
///  - 我们用它的 `IsIgnored(rel, isDir)` 做**扫描期过滤**，不再翻译成 tar `--exclude`，
///    所以不会出现“取反规则被丢掉”的老问题
///  - 谓词是纯函数 ⇒ 重复应用结果不变（幂等）；同一条路径问两次答案必然一致
public static class GitIgnoreSupport
{
    public sealed class Result
    {
        public string File = "";
        public int Rules;
        public int Negations;
        public List<string> Warnings = new();
        public override string ToString() =>
            $"{Path.GetFileName(File)} · {Rules} 条规则（含 {Negations} 条取反）";
    }

    public static string DefaultPath(string srcDir) => Path.Combine(srcDir, ".gitignore");

    /// 统计/日志用：规则条数与取反条数（不改变匹配行为）
    public static Result Load(IFileSystem fs, string? gitignorePath)
    {
        var r = new Result { File = gitignorePath ?? "" };
        if (string.IsNullOrWhiteSpace(gitignorePath) || !fs.FileExists(gitignorePath))
        {
            r.Warnings.Add("没找到 .gitignore：" + (gitignorePath ?? ""));
            return r;
        }
        var path = gitignorePath!;

        IgnoreList list;
        try { list = new IgnoreList(gitignorePath, MatchFlags.NONE); }
        catch (Exception ex) { r.Warnings.Add("解析失败：" + ex.Message); return r; }

        // MAB.DotIgnore 只吃单个文件，不会自动叠加子目录的 .gitignore；
        // 跨层“最后匹配胜出”需要区分“命中取反”与“完全没命中”，而它的 IsIgnored 只回 bool。
        // 所以这里**明确不支持嵌套**：探测到就在告警里说清楚，绝不静默按错的规则跑。
        try
        {
            var rootDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            if (rootDir.Length > 0 && fs.DirectoryExists(rootDir))
            {
                int nested = 0;
                foreach (var e in fs.EnumerateTree(rootDir, ignoreInaccessible: true))
                {
                    if (e.IsDirectory || !string.Equals(Path.GetFileName(e.FullName), ".gitignore", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(Path.GetFullPath(e.FullName), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) continue;
                    nested++;
                    if (nested >= 32) break;
                }
                if (nested > 0) r.Warnings.Add(I18n.T("gi.nestedUnsupported", nested));
            }
        }
        catch { }

        foreach (var rule in list.Rules)
        {
            var raw = (rule.OriginalPattern ?? "").Trim();
            if (raw.Length == 0 || raw.StartsWith("#")) continue;
            r.Rules++;
            if (raw.StartsWith("!")) r.Negations++;
        }
        return r;
    }

    /// 过滤谓词（纯函数）：给定相对路径与是否目录，返回是否被忽略。
    /// 没有可用文件时返回 null（= 不过滤），调用方据此跳过整段逻辑。
    public static Func<string, bool, bool>? Filter(IFileSystem fs, string? gitignorePath)
    {
        if (string.IsNullOrWhiteSpace(gitignorePath) || !fs.FileExists(gitignorePath)) return null;
        var path = gitignorePath!;
        IgnoreList list;
        try { list = new IgnoreList(path, MatchFlags.NONE); }
        catch { return null; }
        return (rel, isDir) =>
        {
            try { return list.IsIgnored(rel.Replace('\\', '/'), isDir); }
            catch { return false; }
        };
    }

    /// 兼容旧调用点
    public static Func<string, bool, bool> Matcher(IFileSystem fs, string? gitignorePath) => Filter(fs, gitignorePath) ?? ((_, _) => false);
}