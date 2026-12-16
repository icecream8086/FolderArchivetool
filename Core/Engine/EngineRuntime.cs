using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FolderArchiver;

/// 作业事件出口：日志、界面行与进度统一从这里出（Core 不直接碰 Serilog/Console/IProgress）。
public interface IJobReporter
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
    void UiLine(string message);
    void Progress(JobState state);
}

/// 后台工作线程句柄（Thread 的受控子集）。
public interface IJobWorker : IDisposable
{
    bool IsAlive { get; }
    void Join(int millisecondsTimeout);
}

/// 作业执行器端口：线程、Task 与休眠统一从这里走，测试可替换。
public interface IJobExecutor
{
    IJobWorker StartThread(Action work, string name, bool background = true);
    Task Run(Action work);
    Task Run(Func<Task> work);
    void Sleep(int milliseconds);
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
    public required IFileSystem Files { get; init; }
    public required IJobReporter Reporter { get; init; }
    public required IBenchmark Benchmark { get; init; }
    public required IJobExecutor Executor { get; init; }
    public string CacheRoot { get; init; } = Path.GetTempPath();
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}
