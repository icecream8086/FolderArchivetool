using System.Collections.Generic;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// UploadUiPolicy 的白盒部分：在有限枚举域上确认 C# 实现与规格模型一致。
/// “对所有输入成立”由 UiSpecTests 里的 Z3 规格证明补上，两者合起来才是一道门。
public class UiPolicyTests
{
    [Fact]
    public void StreamMode_ClearsVolumeAndPack_ForAllSmallInputs()
    {
        var packs = new[] { UploadUiPolicy.PackSingle, UploadUiPolicy.PackAuto, UploadUiPolicy.PackFair };
        foreach (var pack in packs)
            foreach (var vol in new[] { 0, 1, 100, 4096 })
            {
                var s = UploadUiPolicy.Normalize(false, vol, pack);
                Assert.False(s.Multipart);
                Assert.Equal(0, s.VolumeMb);                       // 流式必须把分卷收回 0
                Assert.Equal(UploadUiPolicy.PackSingle, s.PackIndex);
                Assert.False(UploadUiPolicy.PartEnabled(s));
                Assert.False(UploadUiPolicy.ThreadsEnabled(s));
                Assert.False(UploadUiPolicy.VolumeEnabled(s));
                Assert.False(UploadUiPolicy.PackEnabled(s));
            }
    }

    [Fact]
    public void MultipartMode_KeepsUserChoices()
    {
        var s = UploadUiPolicy.Normalize(true, 512, UploadUiPolicy.PackFair);
        Assert.True(s.Multipart);
        Assert.Equal(512, s.VolumeMb);                             // 分片模式原样保留
        Assert.Equal(UploadUiPolicy.PackFair, s.PackIndex);
        Assert.True(UploadUiPolicy.PartEnabled(s));
        Assert.True(UploadUiPolicy.ThreadsEnabled(s));
        Assert.True(UploadUiPolicy.VolumeEnabled(s));
        Assert.True(UploadUiPolicy.PackEnabled(s));
    }

    [Fact]
    public void Normalize_ClampsOutOfRange()
    {
        var s = UploadUiPolicy.Normalize(true, -5, 99);
        Assert.Equal(0, s.VolumeMb);
        Assert.Equal(UploadUiPolicy.PackFair, s.PackIndex);

        var s2 = UploadUiPolicy.Normalize(true, 10, -3);
        Assert.Equal(UploadUiPolicy.PackSingle, s2.PackIndex);
    }

    [Fact]
    public void Normalize_IsIdempotent()
    {
        foreach (var mp in new[] { false, true })
            foreach (var pack in new[] { 0, 1, 2 })
            {
                var once = UploadUiPolicy.Normalize(mp, 256, pack);
                var twice = UploadUiPolicy.Normalize(once.Multipart, once.VolumeMb, once.PackIndex);
                Assert.Equal(once, twice);
            }
    }
}
