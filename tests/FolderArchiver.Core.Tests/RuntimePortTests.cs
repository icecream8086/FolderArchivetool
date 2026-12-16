using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 运行时端口：Engine.Verify 只依赖注入的 IToolRunner，不碰真实 Process。
public class RuntimePortTests
{
    sealed class FakeProcess : IToolProcess
    {
        readonly int exitCode;
        public FakeProcess(int exitCode)
        {
            this.exitCode = exitCode;
            StandardInput = new MemoryStream();
            StandardOutput = new MemoryStream();
            StandardError = new StreamReader(new MemoryStream());
        }
        public Stream StandardInput { get; }
        public Stream StandardOutput { get; }
        public StreamReader StandardError { get; }
        public bool HasExited => true;
        public int ExitCode => exitCode;
        public bool WaitForExit(int milliseconds) => true;
        public void WaitForExit() { }
        public void Kill(bool entireProcessTree) { }
        public void Dispose() { StandardInput.Dispose(); StandardOutput.Dispose(); StandardError.Dispose(); }
    }

    sealed class FakeRunner : IToolRunner
    {
        readonly int exitCode;
        public readonly List<ToolLaunch> Launches = new();
        public FakeRunner(int exitCode) => this.exitCode = exitCode;
        public string Resolve(string tool, string? systemFallback = null) => tool;
        public IToolProcess Start(ToolLaunch launch)
        {
            Launches.Add(launch);
            return new FakeProcess(exitCode);
        }
    }

    sealed class SilentReporter : IJobReporter
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
        public void UiLine(string message) { }
        public void Progress(JobState state) { }
    }

    sealed class EmptyBenchmark : IBenchmark
    {
        public BenchData LoadFor(string srcDir) => new();
        public void Learn(int files, long bytes, double seconds, int shards, int level, string? srcDir = null) { }
    }

    sealed class InlineExecutor : IJobExecutor
    {
        public IJobWorker StartThread(Action work, string name, bool background = true)
        {
            work();
            return new Done();
        }
        public Task Run(Action work) { work(); return Task.CompletedTask; }
        public Task Run(Func<Task> work) => work();
        public void Sleep(int milliseconds) { }
        sealed class Done : IJobWorker
        {
            public bool IsAlive => false;
            public void Join(int millisecondsTimeout) { }
            public void Dispose() { }
        }
    }

    static EngineRuntime Runtime(FakeRunner runner) => new()
    {
        Tools = runner,
        Files = new SystemFileSystem(),
        Reporter = new SilentReporter(),
        Benchmark = new EmptyBenchmark(),
        Executor = new InlineExecutor(),
    };

    [Fact]
    public void Verify_UsesInjectedToolRunner()
    {
        var runner = new FakeRunner(0);
        Assert.True(Engine.Verify(Runtime(runner), "a.tar.zst"));
        var launch = Assert.Single(runner.Launches);
        Assert.Equal("zstd.exe", launch.Tool);
        Assert.Contains("--no-progress", launch.Args);
        Assert.Contains("-t", launch.Args);
        Assert.Contains("a.tar.zst", launch.Args);
    }

    [Fact]
    public void Verify_BadExitCode_ReturnsFalse()
        => Assert.False(Engine.Verify(Runtime(new FakeRunner(2)), "a.tar.zst"));

    [Fact]
    public void ThreadJobExecutor_RunsAndJoinsWorker()
    {
        var executor = new ThreadJobExecutor();
        var done = new System.Threading.ManualResetEventSlim();
        using var worker = executor.StartThread(() => done.Set(), "unit-test-worker");
        worker.Join(3000);
        Assert.True(done.IsSet);
        Assert.False(worker.IsAlive);
    }

    [Fact]
    public void AppLogReporter_Progress_ForwardsToCallback()
    {
        var reporter = new AppLogReporter();
        JobState? got = null;
        reporter.OnProgress = s => got = s;
        var state = new JobState();
        reporter.Progress(state);
        Assert.Same(state, got);
    }

    [Fact]
    public void AppLogReporter_UiLine_ForwardsToCallback()
    {
        var reporter = new AppLogReporter();
        string? got = null;
        reporter.OnUiLine = s => got = s;
        reporter.UiLine("hello ui");
        Assert.Equal("hello ui", got);
    }
}
