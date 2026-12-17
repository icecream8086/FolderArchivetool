using System;
using System.Diagnostics;
using System.IO;

namespace FolderArchiver;

/// OS 进程适配器：唯一直接调用 Process.Start 的引擎侧实现。
public sealed class ProcessToolRunner : IToolRunner
{
    public string Resolve(string tool, string? systemFallback = null) => ToolLocator.Resolve(tool, systemFallback);

    public IToolProcess Start(ToolLaunch launch)
    {
        var psi = new ProcessStartInfo(Resolve(launch.Tool, launch.SystemFallback))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = launch.RedirectOutput,
            RedirectStandardError = launch.RedirectError,
            RedirectStandardInput = launch.RedirectInput,
        };
        if (!string.IsNullOrEmpty(launch.WorkDir)) psi.WorkingDirectory = launch.WorkDir;
        foreach (var a in launch.Args) psi.ArgumentList.Add(a);
        return new ProcessToolProcess(Process.Start(psi)!);
    }

    sealed class ProcessToolProcess : IToolProcess
    {
        readonly Process inner;
        public ProcessToolProcess(Process p) => inner = p;
        public Stream StandardInput => inner.StandardInput.BaseStream;
        public Stream StandardOutput => inner.StandardOutput.BaseStream;
        public StreamReader StandardError => inner.StandardError;
        public bool HasExited => inner.HasExited;
        public int ExitCode => inner.ExitCode;
        public bool WaitForExit(int milliseconds) => inner.WaitForExit(milliseconds);
        public void WaitForExit() => inner.WaitForExit();
        public void Kill(bool entireProcessTree) => inner.Kill(entireProcessTree);
        public void Dispose() { try { inner.Dispose(); } catch { } }
    }
}
