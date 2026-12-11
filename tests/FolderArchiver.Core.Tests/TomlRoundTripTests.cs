using System;
using System.Collections.Generic;
using System.IO;
using FolderArchiver;
using Tomlyn;
using Tomlyn.Model;
using Xunit;

namespace FolderArchiver.Tests;

/// TOML 一律走轮子（Tomlyn）：写出用 `TomlSerializer.Serialize`，读入用 `Deserialize`。
/// 这里钉住三件事：往返不丢字段、带特殊字符的键会被正确引用、文件能被我们的读取路径原样读回。
public class TomlRoundTripTests
{
    [Fact]
    public void BenchSave_IsWrittenByTomlyn_AndRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), "fa-toml-" + Guid.NewGuid().ToString("N") + ".toml");
        try
        {
            var d = new BenchData { Fingerprint = "C:|NTFS|cpu:12", Cores = 12, TtlDays = 30, Knee = 4,
                                    MeasuredAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"), Runs = 3, LastLevel = 3, LastShards = 4 };
            d.Tau[4] = 22.5; d.TauEff[4] = 20.25; d.RSeqMbS = 900; d.SpawnTarMs = 21.5;
            d.Zstd[3] = new LaneStat { StreamMbS = 210, LaneMbS = 120, Ratio = 2.6 };
            Bench.Save(d, path);

            var text = File.ReadAllText(path);
            Assert.Contains("[bench]", text);
            Assert.Contains("volumes", text);

            // 轮子读回：结构可解析，字段不丢
            var model = TomlSerializer.Deserialize<TomlTable>(text);
            var bench = (TomlTable)model!["bench"]!;
            Assert.Equal(12L, Convert.ToInt64(bench["cores"]));
            var vols = (TomlTable)bench["volumes"]!;
            var one = (TomlTable)vols["C:|NTFS"]!;
            Assert.Equal("C:|NTFS|cpu:12", one["fingerprint"]);
            Assert.Equal(4L, Convert.ToInt64(one["knee"]));
            var src = (TomlTable)one["source"]!;
            Assert.Equal(22.5, Convert.ToDouble(src["tau_k4_us"]));

            // 我们的读取路径也能读回同一份
            var (loaded, machine) = Bench.LoadFileFrom(path);
            Assert.Equal(22.5, loaded["C:|NTFS"].Tau[4]);
            Assert.Equal(20.25, loaded["C:|NTFS"].TauEff[4]);
            Assert.True(machine.Cores > 0);
        }
        finally { try { File.Delete(path); } catch { } }
    }

    [Fact]
    public void KeysWithDotsOrSpaces_AreQuoted()
    {
        var path = Path.Combine(Path.GetTempPath(), "fa-toml-" + Guid.NewGuid().ToString("N") + ".toml");
        try
        {
            var d = new BenchData { Fingerprint = "unc:host|NTFS|cpu:8", Cores = 8, MeasuredAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") };
            d.Tau[1] = 80;
            Bench.Save(d, path);
            var text = File.ReadAllText(path);
            Assert.Contains("\"unc:host|NTFS\"", text);       // 不确定字符的键必须被引号包住
            var (loaded, _) = Bench.LoadFileFrom(path);
            Assert.Equal(80, loaded["unc:host|NTFS"].Tau[1]);
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
