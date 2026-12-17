using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DotNetEnv;
using Tomlyn;
using Tomlyn.Model;

namespace FolderArchiver;

public static class Settings
{
    public static string AppDir => AppContext.BaseDirectory;
    public static string TomlPath => Path.Combine(AppDir, "archiver.toml");
    public static string EnvPath => Path.Combine(AppDir, ".env");

    /// 路径解析：%VAR% 展开 → 相对路径按 exe 目录 → 绝对路径原样
    public static string ResolvePath(string p)
    {
        p = (p ?? "").Trim();
        if (p.Length == 0) return "";
        try { p = Environment.ExpandEnvironmentVariables(p); } catch { }
        if (p.Length == 0) return "";
        var full = Path.IsPathRooted(p) ? p : Path.Combine(AppDir, p);
        try { full = Path.GetFullPath(full); } catch { }   // 统一分隔符（正斜杠也收敛成 Windows 风格）
        return full;
    }

    /// 机器基准的落点：不要跟着 exe 到处放（同一台机换一份 exe 就丢一份基准）
    /// 优先 [bench] path（支持 %VAR% 与相对路径），否则 <LOCALAPPDATA>\FolderArchiver\bench.toml
    public static string BenchPath()
    {
        try
        {
            var p = ResolvePath(Str(Table(LoadToml(), "bench"), "path"));
            if (p.Length > 0) return p;
        }
        catch { }
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(baseDir)) baseDir = AppDir;
        return Path.Combine(baseDir, "FolderArchiver", "bench.toml");
    }

    /// 一次读盘拿到全部配置（原来 LoadUi/LoadLog/Load/Profiles 各读一遍 toml）
    public static SettingsBundle LoadAll(string? profile = null)
    {
        var b = new SettingsBundle();
        var root = LoadToml();
        b.Ui = ParseUi(root);
        b.Log = ParseLog(root);
        b.S3 = ParseS3(root, profile, out var profiles);
        b.Profiles = profiles;
        return b;
    }

    /// 分片/暂存统一缓存根目录：toml [cache] dir（相对路径按 exe 目录解析），空 = %TEMP%
    public static string CacheRoot()
    {
        try
        {
            var t = Table(LoadToml(), "cache");
            var dir = ResolvePath(Str(t, "dir"));
            if (dir.Length == 0) return Path.GetTempPath();
            return dir;
        }
        catch { return Path.GetTempPath(); }
    }

    static TomlTable LoadToml()
    {
        try
        {
            if (!File.Exists(TomlPath)) return new TomlTable();
            return TomlSerializer.Deserialize<TomlTable>(File.ReadAllText(TomlPath)) ?? new TomlTable();
        }
        catch { return new TomlTable(); }
    }

    static TomlTable? Table(TomlTable? t, string key)
        => t != null && t.TryGetValue(key, out var v) && v is TomlTable tt ? tt : null;

    static string Str(TomlTable? t, string key, string dflt = "")
        => t != null && t.TryGetValue(key, out var v) && v != null ? v.ToString() ?? dflt : dflt;

    static bool Bool(TomlTable t, string key, bool dflt)
    {
        if (t == null || !t.TryGetValue(key, out var v) || v == null) return dflt;
        if (v is bool b) return b;
        return bool.TryParse(v.ToString(), out var r) ? r : dflt;
    }

    public static LogSettings LoadLog() => ParseLog(LoadToml());

    static LogSettings ParseLog(TomlTable root)
    {
        var lg = new LogSettings();
        var t = Table(root, "log");
        if (t == null) return lg;
        lg.Level = Str(t, "level", "Information");
        lg.Path = Str(t, "path", "logs/FolderArchiver.log");
        lg.Rolling = Str(t, "rolling", "day");
        var mm = Str(t, "max_mb", "10");
        if (int.TryParse(mm, out var m) && m > 0) lg.MaxMb = m;
        var rt = Str(t, "retained", "7");
        if (int.TryParse(rt, out var r) && r >= 0) lg.Retained = r;
        return lg;
    }

    public static UiSettings LoadUi() => ParseUi(LoadToml());

    static UiSettings ParseUi(TomlTable root)
    {
        var ui = new UiSettings();
        var t = Table(root, "ui");
        if (t != null)
        {
            ui.Language = Str(t, "language", "auto");
            ui.Theme = Str(t, "theme", "auto");
            var exm = Str(t, "extract", "auto");
            if (exm is "single" or "parallel" or "auto") ui.Extract = exm;
            var pk = Str(t, "pack", "single");
            if (pk is "single" or "fair" or "auto") ui.Pack = pk;
            ui.PackUser = Bool(t, "pack_user", false);
            var mf = Str(t, "manifest_format", "txt");
            if (mf is "txt" or "json" or "both") ui.ManifestFormat = mf;
            var fs = Str(t, "font_scale", "1.0");
            if (float.TryParse(fs, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fsv) && fsv > 0.5f && fsv < 2f)
                ui.FontScale = fsv;
        }
        return ui;
    }

    public static List<string> Profiles(out string active)
    {
        active = "";
        var list = new List<string>();
        var s3 = Table(LoadToml(), "s3");
        if (s3 == null) return list;
        active = Str(s3, "active");
        var profs = Table(s3, "profiles");
        if (profs != null) list.AddRange(profs.Keys);
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    /// 档案格式写回 [ui] 段
    /// 只改 toml 里的一个键（保留其余内容与注释）；section 形如 "ui" / "s3"
    public static void Patch(string section, string key, string value)
    {
        try
        {
            if (!File.Exists(TomlPath)) return;
            var lines = PatchLines(File.ReadAllLines(TomlPath), section, key, value);
            File.WriteAllLines(TomlPath, lines, new System.Text.UTF8Encoding(false));
            AppLog.Info($"配置写回 [{section}] {key} = {value}");
        }
        catch (Exception ex) { AppLog.Warn("配置写回失败: " + ex.Message); }
    }

    /// 纯函数：只在指定 [section] 到下一个 [section] 之间查找/插入 key，避免改到后面同名段里的 key。
    public static string[] PatchLines(string[] lines, string section, string key, string value)
    {
        var result = lines.ToList();
        int head = result.FindIndex(l => l.Trim() == "[" + section + "]");
        if (head < 0) return lines;
        int end = result.FindIndex(head + 1, l => { var t = l.Trim(); return t.StartsWith("[") && t.EndsWith("]"); });
        if (end < 0) end = result.Count;
        var line = key + " = " + value;
        int at = -1;
        for (int i = head + 1; i < end; i++)
        {
            var t = result[i].TrimStart();
            if (t.StartsWith(key + " ") || t.StartsWith(key + "=")) { at = i; break; }
        }
        if (at >= 0) result[at] = line; else result.Insert(head + 1, line);
        return result.ToArray();
    }

    public static S3Config Load(string? profile = null) => ParseS3(LoadToml(), profile, out _);

    static S3Config ParseS3(TomlTable root, string? profile, out List<string> profiles)
    {
        var cfg = new S3Config();
        var s3 = Table(root, "s3");
        TomlTable? prof = s3;

        var names = new List<string>();
        var profs = Table(s3, "profiles");
        if (profs != null) names.AddRange(profs.Keys);
        names.Sort(StringComparer.OrdinalIgnoreCase);
        profiles = names;

        string? name = profile;
        if (string.IsNullOrEmpty(name)) name = Str(s3, "active");
        if (!string.IsNullOrEmpty(name) && profs != null && profs.TryGetValue(name, out var pv) && pv is TomlTable pt)
            prof = pt;
        cfg.ProfileName = name ?? "";

        cfg.Endpoint = Str(prof, "endpoint", Str(s3, "endpoint")).TrimEnd('/');
        cfg.Bucket = Str(prof, "bucket", Str(s3, "bucket"));
        cfg.Prefix = Str(prof, "prefix", Str(s3, "prefix")).Trim('/');
        var region = Str(prof, "region");

        // .env 交给 DotNetEnv（Env.Load 不覆盖已有变量 → 进程环境天然优先）
        var candidates = new[]
        {
            "AWS_ACCESS_KEY_ID", "S3_ACCESS_KEY_ID", "RUSTFS_ACCESS_KEY",
            "AWS_SECRET_ACCESS_KEY", "S3_SECRET_ACCESS_KEY", "RUSTFS_SECRET_KEY",
            "AWS_SESSION_TOKEN", "AWS_REGION", "AWS_DEFAULT_REGION"
        };
        var preexisting = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var n in candidates)
            preexisting[n] = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(n));

        try { if (File.Exists(EnvPath)) Env.Load(EnvPath); } catch { }

        string Pick(string[] names, out string source)
        {
            source = "";
            foreach (var n in names)
            {
                var v = Environment.GetEnvironmentVariable(n);
                if (string.IsNullOrEmpty(v)) continue;
                source = ((preexisting.TryGetValue(n, out var was) && was) ? "env:" : ".env:") + n;
                return v;
            }
            return "";
        }

        cfg.AccessKey = Pick(new[] { "AWS_ACCESS_KEY_ID", "S3_ACCESS_KEY_ID", "RUSTFS_ACCESS_KEY" }, out var src);
        cfg.SecretKey = Pick(new[] { "AWS_SECRET_ACCESS_KEY", "S3_SECRET_ACCESS_KEY", "RUSTFS_SECRET_KEY" }, out _);
        cfg.SessionToken = Pick(new[] { "AWS_SESSION_TOKEN" }, out _);
        var reg = Pick(new[] { "AWS_REGION", "AWS_DEFAULT_REGION" }, out _);
        cfg.Region = !string.IsNullOrEmpty(region) ? region : (string.IsNullOrEmpty(reg) ? "us-east-1" : reg);
        cfg.CredSource = src;

        // 分片大小：profile 覆盖 > [s3] 全局 > 8
        var ps = Str(prof, "part_size_mb", Str(s3, "part_size_mb", "8"));
        if (int.TryParse(ps, out var psv) && psv >= 5 && psv <= 1024) cfg.PartSizeMb = psv;
        return cfg;
    }
}