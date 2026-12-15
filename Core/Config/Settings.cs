using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using DotNetEnv;
using Tomlyn;
using Tomlyn.Model;

namespace FolderArchiver;

public sealed class UiSettings
{
    public string Language = "auto";   // auto | zh | en
    public string Theme = "auto";      // auto | light | dark
    public float FontScale = 1f;       // 0.9 小 / 1.0 标准 / 1.15 大
    public string ManifestFormat = "txt";   // txt | json | both
    public string Pack = "single";          // single | fair | auto
    public bool PackUser;                   // 用户是否明确选过（有机器基准时默认「自动」）
    public string Extract = "auto";         // single | parallel | auto
}

public sealed class S3Config
{
    public string Endpoint = "";
    public string Region = "us-east-1";
    public string Bucket = "";
    public string Prefix = "";
    public string AccessKey = "";
    public string SecretKey = "";
    public string SessionToken = "";
    public string CredSource = "";
    public string ProfileName = "";
    public int PartSizeMb = 8;      // 全局分片大小：越大 PUT 次数越少（A 操作计费）

    public string Describe() =>
        string.IsNullOrEmpty(Endpoint)
            ? I18n.T("status.notConfigured")
            : $"{Endpoint} · bucket={Bucket} · region={Region} · {I18n.T("status.cred")}={CredSource}";

    /// OpenDAL 的连接选项（唯一一份：endpoint/region/凭据/path-style）
    public Dictionary<string, string> OpenDalOptions()
    {
        var o = new Dictionary<string, string>
        {
            ["endpoint"] = Endpoint,
            ["region"] = Region,
            ["bucket"] = Bucket,
            ["access_key_id"] = AccessKey,
            ["secret_access_key"] = SecretKey,
            ["enable_virtual_host_style"] = "false",
            ["disable_config_load"] = "true",
            ["disable_ec2_metadata"] = "true",
        };
        if (!string.IsNullOrEmpty(SessionToken)) o["session_token"] = SessionToken;
        return o;
    }

    /// AWSSDK 的连接参数（唯一一份）：path-style + 关掉 AWS 特有校验头（RustFS/MinIO 不认）
    public AmazonS3Config AwsClientConfig()
    {
        var c = new AmazonS3Config
        {
            ServiceURL = Endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = Region,
            UseHttp = Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase),
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            Timeout = TimeSpan.FromMinutes(30),
        };
        return c;
    }

    /// **唯一**的 key 规则：传进来的都是「逻辑 key」（不带 prefix），这里拼一次 prefix。
    /// 幂等：已经以 prefix 开头就不再重复加 —— 两个 SDK 各自拼前缀曾经导致
    /// 流式归档写到 archives/archives/…、分片归档写到 archives/… 的分裂。
    /// 用户直接粘贴的公开链接 / path-style 地址 / s3:// 链接也在这里收敛成逻辑 key。
    public string ResolveKey(string input)
    {
        var s = (input ?? "").Trim();
        if (s.Length == 0) return "";
        var lower = s.ToLowerInvariant();
        bool isUrl = false;
        if (lower.StartsWith("s3://", StringComparison.Ordinal))
        {
            isUrl = true;
            var rest = s[5..];
            var slash = rest.IndexOf('/');
            s = slash >= 0 ? rest[(slash + 1)..] : "";
        }
        else if (lower.StartsWith("http://", StringComparison.Ordinal) || lower.StartsWith("https://", StringComparison.Ordinal))
        {
            isUrl = true;
            var scheme = s.IndexOf("://", StringComparison.Ordinal) + 3;
            var slash = s.IndexOf('/', scheme);
            s = slash >= 0 ? s[(slash + 1)..] : "";
        }
        if (isUrl)
        {
            var cut = s.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) s = s[..cut];
            try { s = Uri.UnescapeDataString(s); } catch { }
        }
        s = s.TrimStart('/');
        if (isUrl)
        {
            // path-style endpoint: /<bucket>/<key>；公开链接: /<prefix>/<key>（prefix 去重后交给 ObjectKey）
            var bucket = (Bucket ?? "").Trim('/');
            if (bucket.Length > 0 && s.StartsWith(bucket + "/", StringComparison.Ordinal)) s = s[(bucket.Length + 1)..];
            var p = (Prefix ?? "").Trim('/');
            if (p.Length > 0 && s.StartsWith(p + "/", StringComparison.Ordinal)) s = s[(p.Length + 1)..];
        }
        return s;
    }

    public string ObjectKey(string key)
    {
        var k = ResolveKey(key);
        var p = (Prefix ?? "").Trim('/');
        if (p.Length == 0) return k;
        return k.StartsWith(p + "/", StringComparison.Ordinal) ? k : p + "/" + k;
    }
}

public sealed class SettingsBundle
{
    public UiSettings Ui = new();
    public LogSettings Log = new();
    public S3Config S3 = new();
    public List<string> Profiles = new();
}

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
            var lines = File.ReadAllLines(TomlPath).ToList();
            int head = lines.FindIndex(l => l.Trim() == "[" + section + "]");
            if (head < 0) return;
            int at = lines.FindIndex(head, l => l.TrimStart().StartsWith(key + " ") || l.TrimStart().StartsWith(key + "="));
            var line = key + " = " + value;
            if (at >= 0 && at > head) lines[at] = line;
            else lines.Insert(head + 1, line);
            File.WriteAllLines(TomlPath, lines, new System.Text.UTF8Encoding(false));
            AppLog.Info($"配置写回 [{section}] {line}");
        }
        catch (Exception ex) { AppLog.Warn("配置写回失败: " + ex.Message); }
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
