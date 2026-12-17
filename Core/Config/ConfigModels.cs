using System;
using System.Collections.Generic;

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


public sealed class LogSettings
{
    public string Level = "Information";     // Verbose|Debug|Information|Warning|Error|Fatal
    public string Path = "logs/FolderArchiver.log"; // 相对路径 = exe 同目录；留空 = 不写文件
    public string Rolling = "day";           // hour|day|month|size|none
    public int MaxMb = 10;                   // rolling = size 时单片上限
    public int Retained = 7;                 // 保留文件数
}
