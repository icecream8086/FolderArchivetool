using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace FolderArchiver.Tests;

/// 用 Z3（SMT-LIB2）证明性质：写 .smt2 → z3 -smt2 → 必须回 unsat。
/// 断言“反例不存在”，覆盖的是整类输入，而不是抽几个样本。
///
/// 两条纪律（吃过亏）：
///  1) **只写线性算术**（Int/Real 的比较与加减、乘以常数）。符号×符号是非线性的，
///     Z3 在这个理论上半可判定，会从毫秒掉到几十秒甚至 unknown —— 那才是“测试超时”的真凶。
///  2) 每次调用都带超时（-t 软 / -T 硬），慢规格变成“明确失败”，而不是整轮测试悬停。
public static class Z3
{
    static string? _exe;
    const int SoftMs = 8000;
    const int HardSec = 12;

    public static string Exe()
    {
        if (_exe != null) return _exe;

        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("Z3_EXE"),
            @"C:\ProgramData\chocolatey\bin\z3.exe",
            @"C:\Program Files\z3\bin\z3.exe",
            @"C:\Program Files (x86)\z3\bin\z3.exe",
            Path.Combine(AppContext.BaseDirectory, "z3.exe"),
        };
        foreach (var c in candidates.Where(c => !string.IsNullOrEmpty(c)))
            if (File.Exists(c!)) return _exe = Path.GetFullPath(c!);

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "z3.exe");
                if (File.Exists(p)) return _exe = p;
            }
            catch { }
        }
        throw new InvalidOperationException("找不到 z3.exe：choco install z3，或设 Z3_EXE 环境变量");
    }

    /// 断言反例不存在（unsat）。sat = 规格不成立（附模型），unknown/timeout = 规格写得不够线性。
    public static void Prove(string label, string smt2) => Prove(label, smt2, SoftMs, HardSec);

    /// 允许慢规格放宽超时（例如非线性但可判定的 QF_NRA）
    public static void Prove(string label, string smt2, int softMs, int hardSec)
    {
        var dir = Path.Combine(Path.GetTempPath(), "fa-z3");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, label + ".smt2");
        File.WriteAllText(file, smt2);

        var psi = new ProcessStartInfo(Exe())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-smt2");
        psi.ArgumentList.Add("-t:" + softMs);
        psi.ArgumentList.Add("-T:" + hardSec);
        psi.ArgumentList.Add(file);

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(hardSec * 1000 + 3000))
        {
            try { p.Kill(true); } catch { }
            Assert.Fail($"规格 {label} 超时（>{hardSec}s）：检查是否写成了更难的理论，或把超时再放宽。规格文件：{file}");
        }

        var result = stdout.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l is "sat" or "unsat" or "unknown");

        if (result == "unsat") return;
        if (result == "sat")
            Assert.Fail($"规格 {label} 不成立（z3 给了反例）：{Environment.NewLine}{stdout}{Environment.NewLine}规格文件：{file}");
        Assert.Fail($"规格 {label} 没定论（{result ?? "无输出"}），通常说明写成了非线性/带量词：{Environment.NewLine}{stderr}{Environment.NewLine}规格文件：{file}");
    }
}
