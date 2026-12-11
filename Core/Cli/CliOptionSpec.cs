using System;
using System.Collections.Generic;

namespace FolderArchiver;

/// CLI 的选项表（唯一出处）：名字 / 是否需要值 / 短选项。
/// 加新参数时只改这里，解析、帮助、校验都跟着走。
public sealed class CliOptionSpec
{
    public IReadOnlyDictionary<string, PosixArgs.Spec> ByName { get; }
    public IReadOnlyDictionary<char, string> Shorts { get; }

    CliOptionSpec(Dictionary<string, PosixArgs.Spec> byName, Dictionary<char, string> shorts)
    {
        ByName = byName;
        Shorts = shorts;
    }

    public static CliOptionSpec Build()
    {
        var byName = new Dictionary<string, PosixArgs.Spec>(StringComparer.OrdinalIgnoreCase);
        var shorts = new Dictionary<char, string>();

        void Add(string name, bool hasValue, char? shortName = null, string? alias = null)
        {
            byName[name] = new PosixArgs.Spec(name, hasValue);
            if (shortName is char sc) shorts[sc] = name;
            if (alias != null) byName[alias] = new PosixArgs.Spec(name, hasValue);
        }

        // 模式与帮助
        Add("cli", true, 'c');
        Add("help", false, 'h');
        Add("version", false, 'V');

        // 位置/路径
        Add("src", true, 's');
        Add("dest", true, 'd');
        Add("arc", true, 'a');
        Add("out", true, 'o');
        Add("file", true, 'f');
        Add("key", true, 'k');
        Add("name", true, 'n');

        // 归档参数
        Add("level", true, 'l');
        Add("threads", true, 't');
        Add("exclude", true, 'e');
        Add("vol-mb", true);
        Add("shards", true);
        Add("pack", true);
        Add("manifest-format", true);
        Add("profile", true);
        Add("log", true);
        Add("gitignore-path", true);

        // 上传参数
        Add("part-mb", true, 'p');
        Add("up-threads", true, 'u');
        Add("mode", true, 'm');

        // 开关
        Add("manifest", false);
        Add("with-top-dir", false);
        Add("subdir", false);
        Add("strip", false);
        Add("verify", false);
        Add("full", false);
        Add("gitignore", false);
        Add("debug", false);

        return new CliOptionSpec(byName, shorts);
    }
}
