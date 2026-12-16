using System.Collections.Generic;
using System.IO;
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

    [Fact]
    public void Verify_UsesInjectedToolRunner()
    {
        var runner = new FakeRunner(0);
        Assert.True(Engine.Verify(runner, "a.tar.zst"));
        var launch = Assert.Single(runner.Launches);
        Assert.Equal("zstd.exe", launch.Tool);
        Assert.Contains("--no-progress", launch.Args);
        Assert.Contains("-t", launch.Args);
        Assert.Contains("a.tar.zst", launch.Args);
    }

    [Fact]
    public void Verify_BadExitCode_ReturnsFalse()
        => Assert.False(Engine.Verify(new FakeRunner(2), "a.tar.zst"));
}
