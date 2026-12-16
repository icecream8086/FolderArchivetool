using System;
using System.IO;

namespace FolderArchiver;

/// 输出文件名的唯一规则（纯函数，可单测）：
///  - 用户给了名字 → 用它（补齐 .tar.zst 后缀、去掉目录部分）
///  - 没给 → 源文件夹名_时间戳.tar.zst
///  - 目标已存在 → 自动加 _2 / _3 …（**绝不静默覆盖**上一次的归档）
public static class OutputName
{
    public const string Ext = ".tar.zst";

    public static string Suggest(string leaf, DateTime now)
        => (string.IsNullOrWhiteSpace(leaf) ? "archive" : leaf) + "_" + now.ToString("yyyyMMdd_HHmmss") + Ext;

    /// 规整用户输入：只要文件名部分，并保证后缀
    public static string FromUser(string user)
    {
        var n = Path.GetFileName(user.Trim());
        if (string.IsNullOrWhiteSpace(n)) throw new InvalidOperationException(I18n.T("e.nameEmpty"));
        if (!n.EndsWith(Ext, StringComparison.OrdinalIgnoreCase) && !n.EndsWith(".zst", StringComparison.OrdinalIgnoreCase))
            n += Ext;
        var stem = n.Split('.')[0];
        var reserved = stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && stem[3] >= '1' && stem[3] <= '9');
        if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || reserved)
            throw new InvalidOperationException(I18n.T("e.nameInvalid", n));
        return n;
    }

    /// 界面预览用：给用户看“这一趟会写成什么”，避免以为还是上次那个名字。
    public readonly record struct Preview(string FileName, bool Manual, bool Renamed);

    public static Preview Peek(string? user, string leaf, DateTime now, Func<string, bool>? exists = null)
    {
        bool manual = !string.IsNullOrWhiteSpace(user);
        var want = manual ? FromUser(user!) : Suggest(leaf, now);
        if (exists == null || !exists(want)) return new Preview(want, manual, false);
        return new Preview(Resolve(user, leaf, now, exists), manual, true);
    }

    /// 解析最终名字。exists(name) 返回 true 时追加 _2/_3…，最多 999 次。
    public static string Resolve(string? user, string leaf, DateTime now, Func<string, bool>? exists = null)
    {
        var want = string.IsNullOrWhiteSpace(user) ? Suggest(leaf, now) : FromUser(user);
        if (exists == null) return want;

        if (!exists(want)) return want;
        var (stem, suffix) = SplitExt(want);
        for (int i = 2; i <= 999; i++)
        {
            var candidate = stem + "_" + i + suffix;
            if (!exists(candidate)) return candidate;
        }
        throw new InvalidOperationException(I18n.T("e.nameExhausted", stem));
    }

    /// 用户只写 .zst 时也要保留它的后缀再追加 _2，不能按 .tar.zst 的 8 个字符硬截
    static (string Stem, string Ext) SplitExt(string name)
    {
        if (name.EndsWith(Ext, StringComparison.OrdinalIgnoreCase)) return (name[..^Ext.Length], name[^Ext.Length..]);
        if (name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)) return (name[..^4], name[^4..]);
        return (name, "");
    }
}