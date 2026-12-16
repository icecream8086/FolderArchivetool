using System;
using System.Collections.Generic;
using System.IO;

namespace FolderArchiver;

/// 作业日志/界面文本的出口（Core 不直接碰 Serilog/Console）。
public interface IJobReporter
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
    void UiLine(string message);
}

/// 启动一个外部工具进程所需的全部参数（tar/zstd 的二进制查找交给 IToolRunner）。
public sealed record ToolLaunch(string Tool, string? SystemFallback, string[] Args, string? WorkDir,
    bool RedirectOutput, bool RedirectError, bool RedirectInput);

/// 外部工具进程端口（Process 的受控子集）。
public interface IToolProcess : IDisposable
{
    Stream StandardInput { get; }
    Stream StandardOutput { get; }
    StreamReader StandardError { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    bool WaitForExit(int milliseconds);
    void WaitForExit();
    void Kill(bool entireProcessTree);
}

public interface IToolRunner
{
    string Resolve(string tool, string? systemFallback = null);
    IToolProcess Start(ToolLaunch launch);
}

/// 机器基准/自学习的存储出口（实现位于 Runtime，负责 bench.toml）。
public interface IBenchmark
{
    BenchData LoadFor(string srcDir);
    void Learn(int files, long bytes, double seconds, int shards, int level, string? srcDir = null);
}

/// 一次作业的运行时依赖：由入口（Gui/Cli 的 Composition Root）装配，随请求传入 Engine。
/// Core 不再自己 new 具体实现，也不再读 static Settings / AppLog / Bench。
public sealed class EngineRuntime
{
    public required IToolRunner Tools { get; init; }
    public required IJobReporter Reporter { get; init; }
    public required IBenchmark Benchmark { get; init; }
    public string CacheRoot { get; init; } = Path.GetTempPath();
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}
