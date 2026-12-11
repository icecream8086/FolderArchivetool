using System;
using System.Collections.Generic;

namespace FolderArchiver;

/// POSIX 实用工具语法（POSIX.1 §12.2 Utility Syntax Guidelines）的一个子集：
///
///  - 选项以 '-' 起头；单独的 "--" 终止选项解析，其后一律当操作数（guideline 10）
///  - 长选项：`--name` / `--name=value` / `--name value`
///  - 短选项：`-c` / `-cvalue` / `-c value`；布尔开关可以聚合（`-hv`）（guideline 3/4/5/6）
///  - 选项参数可以长得像选项（例如 `--vol-mb -5`），不会被误当成开关
///  - **未知选项、缺参数一律报错**（guideline 11：错误要在标准错误里说清楚），绝不静默猜测
///
/// 以前的做法是「以 '-' 开头就当选项，下一个不以 '-' 开头就当值」，于是
/// `--vol-mb abc` 被当成布尔开关、`--src --weird-dir` 直接吞错；
/// 现在有显式的 spec 表，错就明说。
public static class PosixArgs
{
    public sealed record Spec(string Name, bool HasValue);

    public sealed record Result(
        Dictionary<string, string?> Values,
        HashSet<string> Flags,
        List<string> Operands,
        string? Error);

    public static Result Parse(string[] args,
                               IReadOnlyDictionary<string, Spec> byName,
                               IReadOnlyDictionary<char, string> byShort)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var operands = new List<string>();
        bool endOfOptions = false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (endOfOptions) { operands.Add(a); continue; }
            if (a == "--") { endOfOptions = true; continue; }
            if (a == "-") { operands.Add(a); continue; }

            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                string body = a.Substring(2);
                string name = body;
                string? inline = null;
                int eq = body.IndexOf('=');
                if (eq >= 0) { name = body.Substring(0, eq); inline = body.Substring(eq + 1); }

                if (!byName.TryGetValue(name, out var spec))
                    return Fail(values, flags, operands, "unknown option --" + name);

                if (!spec.HasValue)
                {
                    if (inline != null) return Fail(values, flags, operands, "option --" + name + " takes no value");
                    flags.Add(spec.Name);
                    continue;
                }

                string? v = inline;
                if (v == null)
                {
                    if (i + 1 >= args.Length) return Fail(values, flags, operands, "option --" + name + " requires a value");
                    v = args[++i];
                }
                values[spec.Name] = v;
                continue;
            }

            if (a.Length > 1 && a[0] == '-')
            {
                string body = a.Substring(1);
                for (int c = 0; c < body.Length; c++)
                {
                    char ch = body[c];
                    if (!byShort.TryGetValue(ch, out var nm) || !byName.TryGetValue(nm, out var spec))
                        return Fail(values, flags, operands, "unknown option -" + ch);

                    if (!spec.HasValue) { flags.Add(spec.Name); continue; }

                    string rest = body.Substring(c + 1);
                    string? v = rest.Length > 0 ? rest : null;
                    if (v == null)
                    {
                        if (i + 1 >= args.Length) return Fail(values, flags, operands, "option -" + ch + " requires a value");
                        v = args[++i];
                    }
                    values[spec.Name] = v;
                    break;      // 短选项带值后，簇内剩余字符都属于这个值
                }
                continue;
            }

            operands.Add(a);   // 不以 '-' 开头 → 操作数（mode 之类）
        }

        return new Result(values, flags, operands, null);
    }

    static Result Fail(Dictionary<string, string?> v, HashSet<string> f, List<string> o, string err)
        => new(v, f, o, err);
}
