using System;

namespace FolderArchiver;

/// S3 分片大小的唯一出处。
/// 以前两处各算各的：`Math.Max(5, partMb) * 1024 * 1024` 用的是 **int**，
/// `--part-mb 2048` 就会溢出成负数（2 GiB > int.MaxValue），分片大小变负 → 上传直接坏掉。
public static class S3PartSize
{
    public const int MinMb = 5;        // S3 对“非最后一片”的最小要求
    public const int MaxMb = 5120;     // S3 单片上限 5 GiB
    public const int MaxParts = 10000; // S3 单对象分片数上限

    public static int ClampMb(int mb) => mb < MinMb ? MinMb : mb > MaxMb ? MaxMb : mb;

    /// 分片字节数（long，不会溢出）
    public static long Bytes(int mb) => (long)ClampMb(mb) << 20;

    /// 给定对象长度与期望分片大小，返回既能满足 S3 上限（≤ 10000 片）又不低于 5 MiB 的分片字节数
    public static long BytesFor(long length, int mb)
    {
        long b = Bytes(mb);
        if (length <= 0) return b;
        long need = (length + MaxParts - 1) / MaxParts;   // 片数不超上限所需的最小片大小
        return Math.Max(b, need);
    }
}
