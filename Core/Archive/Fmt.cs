using System;

namespace FolderArchiver;

/// 各处共用的小格式化（原来 Cli 与 MainForm 各写了一份 Human）
public static class Fmt
{
    public static string Human(long n) =>
        n >= 1L << 30 ? $"{n / 1073741824.0:N2} GiB" :
        n >= 1 << 20 ? $"{n / 1048576.0:N1} MiB" :
        n >= 1024 ? $"{n / 1024.0:N0} KiB" : $"{n} B";
}
