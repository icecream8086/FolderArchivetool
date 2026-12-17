using System;
using System.IO;

namespace FolderArchiver;

/// 随包二进制查找（bin\ 子目录优先，其次 exe 同目录，最后系统目录回退）。
public static class ToolLocator
{
    public static string Resolve(string name, string? systemFallback = null)
    {
        var dir = AppContext.BaseDirectory;
        foreach (var p in new[] { Path.Combine(dir, "bin", name), Path.Combine(dir, name) })
            if (File.Exists(p)) return p;
        if (systemFallback != null)
        {
            var sys = Path.Combine(Environment.SystemDirectory, systemFallback);
            if (File.Exists(sys)) return sys;
        }
        return name;
    }
    public static string Tar() => Resolve("tar.exe", "tar.exe");
    public static string Zstd() => Resolve("zstd.exe");
}
