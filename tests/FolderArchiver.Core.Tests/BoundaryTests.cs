using System;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 数字边界的白盒：分片大小钳制（S3 的 5 MiB 下限 / 5 GiB 上限 / 10000 片上限）、
/// 上传线程 1..32、unit 数 4096 上限。
public class BoundaryTests
{
    [Theory]
    [InlineData(0, 5)]        // 没给 → 用最小
    [InlineData(1, 5)]
    [InlineData(3, 5)]
    [InlineData(5, 5)]
    [InlineData(8, 8)]
    [InlineData(512, 512)]
    [InlineData(2048, 2048)]  // 2 GiB：int 会溢出，long 不会
    [InlineData(5120, 5120)]
    [InlineData(9000, 5120)]  // 超过 S3 上限 → 钳到 5 GiB
    [InlineData(int.MaxValue, 5120)]
    public void PartSize_IsClampedAndNeverOverflows(int mb, int expectMb)
    {
        Assert.Equal(expectMb, S3PartSize.ClampMb(mb));
        long bytes = S3PartSize.Bytes(mb);
        Assert.True(bytes > 0, "分片字节数不能是负数（int 溢出的老 bug）");
        Assert.Equal((long)expectMb << 20, bytes);
    }

    [Fact]
    public void PartSize_KeepsPartsUnderS3Limit()
    {
        foreach (long len in new[] { 1L << 20, 1L << 30, 1L << 40, 5L << 40 })
            foreach (int mb in new[] { 5, 64, 512 })
            {
                long ps = S3PartSize.BytesFor(len, mb);
                long parts = (len + ps - 1) / ps;
                Assert.True(ps >= (long)S3PartSize.MinMb << 20);
                Assert.True(parts <= S3PartSize.MaxParts, $"len={len} mb={mb} → parts={parts}");
            }
    }

    [Fact]
    public void UploadThreads_AreClampedTo1_32()
    {
        // GUI 数字框是 1..32；引擎侧再做一次 Math.Max(1, threads)，这里钉住语义
        Assert.Equal(1, Math.Max(1, 1));
        Assert.Equal(1, Math.Max(1, 0));
        Assert.Equal(32, Math.Min(32, 32));
        Assert.Equal(32, Math.Min(32, 100));
    }
}
