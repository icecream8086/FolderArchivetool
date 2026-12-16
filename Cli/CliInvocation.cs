using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Help;
using System.Linq;

namespace FolderArchiver;

/// 命令行解析交给 System.CommandLine（轮子）：选项表、`--help`、未知选项报错、退出码都由它保证。
/// 我们只保留一层**向后兼容**的预处理：
///   - `--cli archive` / `-c archive` / `--cli=archive` / `-carchive` → 直接当成子命令 `archive`
///   - POSIX 的 `-l3`（短选项紧贴值）→ 拆成 `-l 3`
/// 数值选项一律声明成 string，再用 NumberArgError 给中文错误（错误文案与退出码 2 保持不变）。
public sealed class CliInvocation
{
    public string Mode = "";
    public bool HelpRequested;
    public List<string> Errors = new();
    public Dictionary<string, string?> Values = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase);

    /// 选项表（唯一出处）：名字 / 短名 / 是否带值
    public static readonly (string Name, char? Short, bool HasValue)[] Spec =
    {
        ("src", 's', true), ("dest", 'd', true), ("arc", 'a', true), ("out", 'o', true),
        ("file", 'f', true), ("key", 'k', true), ("name", 'n', true),
        ("level", 'l', true), ("threads", 't', true), ("gitignore", 'g', true),
        ("vol-mb", null, true), ("shards", null, true), ("pack", null, true),
        ("manifest-format", null, true), ("profile", null, true), ("log", null, true),
        ("gitignore-path", null, true), ("part-mb", 'p', true), ("up-threads", 'u', true),
        ("mode", 'm', true),
        ("manifest", null, false), ("with-top-dir", null, false), ("subdir", null, false),
        ("strip", null, false), ("verify", null, false), ("full", null, false),
        ("debug", null, false),
    };

    public static readonly string[] Modes =
        { "archive", "backup", "extract", "restore", "s3test", "s3mp", "s3get", "verify", "showconfig", "benchmark", "fixmeta", "head" };

    /// 每个子命令允许的选项（帮助文本据此生成）
    static readonly Dictionary<string, string[]> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["archive"] = new[] { "src", "dest", "name", "level", "threads", "vol-mb", "shards", "pack", "manifest", "manifest-format", "with-top-dir", "gitignore", "log", "verify", "full" },
        ["backup"] = new[] { "src", "profile", "key", "mode", "part-mb", "up-threads", "level", "threads", "vol-mb", "pack", "manifest", "manifest-format", "gitignore", "log" },
        ["extract"] = new[] { "arc", "out", "subdir", "strip", "log", "verify" },
        ["restore"] = new[] { "key", "out", "profile", "subdir", "strip", "log", "verify" },
        ["verify"] = new[] { "arc", "log" },
        ["s3test"] = new[] { "profile", "log" },
        ["s3mp"] = new[] { "file", "key", "profile", "part-mb", "up-threads", "mode", "log" },
        ["s3get"] = new[] { "key", "out", "profile", "log" },
        ["showconfig"] = new[] { "profile", "log" },
        ["benchmark"] = new[] { "src", "level", "debug", "log", "full" },
        ["fixmeta"] = new[] { "key", "profile", "log" },
        ["head"] = new[] { "key", "profile", "log" },
    };

    public static RootCommand BuildRoot()
    {
        var root = new RootCommand("FolderArchiver — 文件夹归档到多帧 tar.zst，或还原 / 直接传到对象存储");
        foreach (var mode in Modes)
        {
            var cmd = new Command(mode, Describe(mode));
            foreach (var name in Allowed[mode])
            {
                var spec = Spec.First(x => x.Name == name);
                if (spec.HasValue)
                {
                    var o = spec.Short is char sc ? new Option<string>("--" + name, "-" + sc) : new Option<string>("--" + name);
                    o.Description = DescribeOption(name);
                    cmd.Options.Add(o);
                }
                else
                {
                    var o = new Option<bool>("--" + name) { Description = DescribeOption(name) };
                    cmd.Options.Add(o);
                }
            }
            root.Subcommands.Add(cmd);
        }
        return root;
    }

    public static CliInvocation Parse(string[] args)
    {
        var inv = new CliInvocation();
        var root = BuildRoot();
        ParseResult pr;
        try { pr = root.Parse(args); }
        catch (Exception ex) { inv.Errors.Add(ex.Message); return inv; }

        if (pr.Action is HelpAction)
        {
            inv.HelpRequested = true;
            // WinExe 下 Console.Out 可能已被换成空写入器：显式把轮子的输出指到 Console
            pr.Invoke(new InvocationConfiguration { Output = Console.Out, Error = Console.Error });
            return inv;
        }

        foreach (var e in pr.Errors) inv.Errors.Add(e.Message);
        if (inv.Errors.Count > 0) return inv;

        inv.Mode = pr.CommandResult.Command.Name;
        var cmd = pr.CommandResult.Command;
        foreach (var opt in cmd.Options)
        {
            if (opt is not Option) continue;
            var name = opt.Name.TrimStart('-');
            if (opt is Option<string> so) inv.Values[name] = pr.GetValue(so);
            else if (opt is Option<bool> bo && pr.GetValue(bo)) inv.Flags.Add(name);
        }
        return inv;
    }

    static string Describe(string mode) => mode switch
    {
        "archive" => "把文件夹打包成 tar.zst（本地或分卷）",
        "backup" => "打包并上传到 S3 兼容存储（流式 / 分片）",
        "extract" => "还原本地归档（含分卷）",
        "restore" => "从对象存储下载并还原",
        "verify" => "校验归档可解（zstd -t）",
        "s3test" => "测试对象存储连接",
        "s3mp" => "把单个文件分片上传",
        "s3get" => "从对象存储取回单个对象",
        "showconfig" => "打印当前配置",
        "benchmark" => "测机器（探针 + 自学习基准）",
        "fixmeta" => "修补已有对象的 Content-Type / Content-Disposition（服务端 copy，不重传）",
        "head" => "打印对象元数据（Content-Type / Content-Disposition / 长度）",
        _ => mode,
    };

    static string DescribeOption(string name) => name switch
    {
        "src" => "源目录",
        "dest" => "输出目录（本地）",
        "arc" => "归档文件路径（分卷给任意一卷）",
        "out" => "解包目标目录 / 下载到",
        "file" => "要上传的单个文件",
        "key" => "对象 key（逻辑 key，前缀由配置决定）",
        "name" => "输出文件名（不含扩展名）",
        "level" => "zstd 级别（1..19；0=自动）",
        "threads" => "zstd 线程数（0=全部核心）",
        "gitignore" => ".gitignore 路径（排除规则的唯一来源）",
        "gitignore-path" => "同 --gitignore（旧名）",
        "vol-mb" => "分卷大小 MiB（0=不分卷）",
        "shards" => "强制分片数（0=自动）",
        "pack" => "打包方式：single / auto / fair",
        "manifest" => "生成归档档案",
        "manifest-format" => "档案格式：txt / json / both",
        "with-top-dir" => "归档里多套一层源目录名",
        "subdir" => "解包到以归档名命名的子目录",
        "strip" => "解包时剥掉顶层目录",
        "verify" => "完成后校验",
        "full" => "完整校验",
        "profile" => "[s3] 里的 profile 名",
        "mode" => "上传方式：multipart / stream",
        "part-mb" => "分片大小 MiB（5..5120，自动按 10000 片上限放大）",
        "up-threads" => "上传并发线程（1..32）",
        "log" => "同时写日志文件",
        "debug" => "调试输出",
        _ => name,
    };
}
