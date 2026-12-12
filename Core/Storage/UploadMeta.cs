using System;
using System.IO;
using System.Text;

namespace FolderArchiver;

/// 上传到对象存储时要带的元数据（纯函数，可单测）：
///  - Content-Type：按扩展名给准确类型（.tar.zst → application/zstd，而不是让浏览器当文本）
///  - Content-Disposition：attachment; filename="…"，浏览器点开就是下载
/// 以前流式上传完全不设这两项，于是对象没有 Content-Type，公开链接被当 txt 打开。
public static class UploadMeta
{
    /// 取用于判断类型的名字（去掉分卷后缀 .001 这类）
    public static string BaseName(string keyOrPath)
    {
        var n = (keyOrPath ?? "").Replace('\\', '/');
        n = n.Substring(n.LastIndexOf('/') + 1);
        if (n.Length == 0) return n;
        int dot = n.LastIndexOf('.');
        if (dot > 0)
        {
            var tail = n.Substring(dot + 1);
            if (tail.Length >= 3 && tail.All(char.IsDigit)) n = n.Substring(0, dot);   // x.tar.zst.007 → x.tar.zst
        }
        return n;
    }

    public static string ContentType(string keyOrPath)
    {
        var n = BaseName(keyOrPath).ToLowerInvariant();
        if (n.EndsWith(".tar.zst") || n.EndsWith(".zst") || n.EndsWith(".tzst")) return "application/zstd";
        if (n.EndsWith(".tar.gz") || n.EndsWith(".tgz") || n.EndsWith(".gz")) return "application/gzip";
        if (n.EndsWith(".tar")) return "application/x-tar";
        if (n.EndsWith(".zip")) return "application/zip";
        if (n.EndsWith(".json")) return "application/json";
        if (n.EndsWith(".md")) return "text/markdown; charset=utf-8";
        if (n.EndsWith(".txt") || n.EndsWith(".log")) return "text/plain; charset=utf-8";
        return "application/octet-stream";
    }

    /// attachment 的 filename 用 ASCII 兜底，非 ASCII 走 RFC 5987 的 filename*，中文名也不会丢
    public static string ContentDisposition(string keyOrPath)
    {
        var name = BaseName(keyOrPath);
        if (name.Length == 0) name = "download";
        var ascii = new StringBuilder();
        bool needsStar = false;
        foreach (var ch in name)
        {
            if (ch < 0x20 || ch > 0x7E) { needsStar = true; ascii.Append('_'); continue; }
            if (ch == '"' || ch == '\\') { needsStar = true; ascii.Append('_'); continue; }
            ascii.Append(ch);
        }
        var disp = "attachment; filename=\"" + ascii + "\"";
        if (needsStar) disp += "; filename*=UTF-8''" + Uri.EscapeDataString(name);
        return disp;
    }
}
