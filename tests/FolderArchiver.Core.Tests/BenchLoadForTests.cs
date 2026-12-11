using System;
using System.IO;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// Bench 的分档读写（纯单元测试，走注入的临时文件路径）：
/// 机器级参数合并、卷档缺失、指纹不一致视为过期、TTL 过期、多卷互不干扰。
public class BenchLoadForTests
{
    static string WriteToml(string body)
    {
        var p = Path.Combine(Path.GetTempPath(), "fa-bench-" + Guid.NewGuid().ToString("N") + ".toml");
        File.WriteAllText(p, body);
        return p;
    }

    static string Q(string s) => "\"" + s.Replace("\\", "/") + "\"";

    [Fact]
    public void MachineLevelParameters_AreMergedIntoVolumeProfile()
    {
        var src = Path.GetTempPath();
        var fp = Bench.Fingerprint(src);
        var key = Bench.VolumeKey(fp);
        var toml = string.Join("\n", new[]
        {
            "[bench]",
            "cores = 12",
            "ttl_days = 30",
            "spawn_tar_ms = 21.5",
            "spawn_zstd_ms = 9.5",
            "",
            "[bench.zstd]",
            "lvl3_stream_mb_s = 210",
            "lvl3_lane_mb_s = 120",
            "lvl3_ratio = 2.6",
            "",
            "[bench.volumes." + Q(key) + "]",
            "fingerprint = " + Q(fp),
            "measured_at = " + Q(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss")),
            "knee = 4",
            "[bench.volumes." + Q(key) + ".source]",
            "r_seq_mb_s = 900",
            "tau_k1_us = 80",
            "tau_k4_us = 22",
        });
        var path = WriteToml(toml);
        try
        {
            var d = Bench.LoadFor(src, path);
            Assert.Equal(12, d.Cores);                 // 机器级参数合并进来
            Assert.True(d.Cores > 0);
            Assert.Equal(30, d.TtlDays);
            Assert.Equal(21.5, d.SpawnTarMs);
            Assert.True(d.Zstd.ContainsKey(3));        // 压缩能力也来自机器级
            Assert.Equal(4, d.Knee);                   // 卷档自己的
            Assert.Equal(22, d.Tau[4]);
            Assert.True(d.Usable());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MissingVolumeProfile_FallsBackToMachineOnly_AndIsUnusable()
    {
        var toml = string.Join("\n", new[]
        {
            "[bench]",
            "cores = 8",
            "[bench.volumes." + Q("Z:") + "]",
            "fingerprint = " + Q("Z:|NTFS|cpu:8"),
            "measured_at = " + Q(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss")),
            "[bench.volumes." + Q("Z:") + ".source]",
            "tau_k1_us = 90",
        });
        var path = WriteToml(toml);
        try
        {
            var d = Bench.LoadFor(Path.GetTempPath(), path);   // 当前卷没有档
            Assert.Equal(8, d.Cores);
            Assert.Empty(d.Tau);
            Assert.False(d.Usable());                          // 没有 tau 就不可用
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FingerprintMismatch_ClearsMeasuredAt()
    {
        var src = Path.GetTempPath();
        var fp = Bench.Fingerprint(src);
        var key = Bench.VolumeKey(fp);
        // 同一卷，但指纹里的 cpu 段与当前机器不同（换核数 ⇒ 旧测量作废）
        var staleFp = fp.Replace("cpu:", "cpu:9");
        if (staleFp == fp) staleFp = fp + "|cpu:9";
        var toml = string.Join("\n", new[]
        {
            "[bench]",
            "cores = 9",
            "[bench.volumes." + Q(key) + "]",
            "fingerprint = " + Q(staleFp),
            "measured_at = " + Q(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss")),
            "[bench.volumes." + Q(key) + ".source]",
            "tau_k1_us = 70",
        });
        var path = WriteToml(toml);
        try
        {
            var d = Bench.LoadFor(src, path);
            Assert.Equal("", d.MeasuredAt);
            Assert.False(d.Usable());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ExpiredBench_IsUnusable()
    {
        var src = Path.GetTempPath();
        var fp = Bench.Fingerprint(src);
        var key = Bench.VolumeKey(fp);
        var toml = string.Join("\n", new[]
        {
            "[bench]",
            "cores = 8",
            "ttl_days = 7",
            "[bench.volumes." + Q(key) + "]",
            "fingerprint = " + Q(fp),
            "measured_at = " + Q(DateTime.Now.AddDays(-40).ToString("yyyy-MM-ddTHH:mm:ss")),
            "[bench.volumes." + Q(key) + ".source]",
            "tau_k1_us = 70",
        });
        var path = WriteToml(toml);
        try
        {
            Assert.False(Bench.LoadFor(src, path).Usable());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SaveThenLoad_KeepsEachVolumeSeparately()
    {
        var path = Path.Combine(Path.GetTempPath(), "fa-bench-" + Guid.NewGuid().ToString("N") + ".toml");
        try
        {
            var a = new BenchData { Fingerprint = "C:|NTFS|cpu:12", Cores = 12, Knee = 4, MeasuredAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") };
            a.Tau[4] = 22;
            Bench.Save(a, path);

            var b = new BenchData { Fingerprint = "D:|NTFS|cpu:12", Cores = 12, Knee = 8, MeasuredAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") };
            b.Tau[8] = 30;
            Bench.Save(b, path);

            var (vols, machine) = Bench.LoadFileFrom(path);
            Assert.Equal(2, vols.Count);
            var kc = Bench.VolumeKey(a.Fingerprint);
            var kd = Bench.VolumeKey(b.Fingerprint);
            Assert.Equal(4, vols[kc].Knee);
            Assert.Equal(8, vols[kd].Knee);
            Assert.Equal(22, vols[kc].Tau[4]);
            Assert.Equal(30, vols[kd].Tau[8]);
            Assert.True(machine.Cores > 0);
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
