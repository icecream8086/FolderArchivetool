using System;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 上传分片计划（OpenDAL 流式与 AWSSDK 分片共用同一份）：
/// 5 MiB ≤ 分片 ≤ 5 GiB、片数 ≤ 10000、边界不溢出。
public class PartPlanTests
{
    const long MiB = 1024L * 1024;

    [Theory]
    [InlineData(0, 1)]      // 空对象至少 1 片
    [InlineData(20, 3)]     // 20 MiB / 8 MiB → 3 片（2 整片 + 1 尾片）
    [InlineData(8, 1)]      // 正好一片
    [InlineData(9, 2)]      // 略超一片 → 2 片
    public void Parts_FollowCeiling(long mb, int expectParts)
    {
        var (size, parts) = S3PartSize.Plan(mb * MiB, 8);
        Assert.Equal(expectParts, parts);
        Assert.True(size >= S3PartSize.MinMb * MiB);
    }

    [Fact]
    public void PartSize_IsClamped_AndNeverOverflows()
    {
        foreach (var mb in new[] { 0, 1, 3, 5, 8, 512, 2048, 5120, 9000, int.MaxValue })
        {
            var (size, parts) = S3PartSize.Plan(1L << 40, mb);   // 1 TiB 对象
            Assert.True(size > 0, "分片字节数必须为正（int 溢出回归）");
            Assert.InRange(size, (long)S3PartSize.MinMb * MiB, (long)S3PartSize.MaxMb * MiB);
            Assert.InRange(parts, 1, S3PartSize.MaxParts);
        }
    }

    [Fact]
    public void HugeObject_EnlargesPartSize_ToStayUnder10000Parts()
    {
        long len = 100L << 40;                    // 100 TiB：5 MiB 分片要 2000 万片，必须自动放大
        var (size, parts) = S3PartSize.Plan(len, 5);
        Assert.True(parts <= S3PartSize.MaxParts);
        Assert.Equal(S3PartSize.MaxParts, parts);
        Assert.True(size >= len / S3PartSize.MaxParts);
    }

    [Fact]
    public void StreamingChunk_MatchesPlan()
    {
        // OpenDAL 流式路径用的是 S3PartSize.Bytes（只看期望值，不看对象长度）
        Assert.Equal(8L * MiB, S3PartSize.Bytes(8));
        Assert.Equal(5L * MiB, S3PartSize.Bytes(0));      // 低于下限夹到 5 MiB
        Assert.Equal(5120L * MiB, S3PartSize.Bytes(9000));
    }
}
