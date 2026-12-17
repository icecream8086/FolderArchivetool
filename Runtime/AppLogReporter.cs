using System;

namespace FolderArchiver;

/// 把 Engine 的报告出口接到现有 Serilog AppLog；进度回调给 GUI 的 OnProgress。
public sealed class AppLogReporter : IJobReporter
{
    public Action<JobState>? OnProgress { get; set; }
    public Action<string>? OnUiLine { get; set; }
    public bool EchoUiToConsole { get; set; }
    public void Info(string message) => AppLog.Info(message);
    public void Warn(string message) => AppLog.Warn(message);
    public void Error(string message, Exception? ex = null) => AppLog.Error(message, ex);
    public void UiLine(string message)
    {
        AppLog.Info(message);
        try { OnUiLine?.Invoke(message); } catch { }
        if (EchoUiToConsole) { try { Console.WriteLine(message); } catch { } }
    }
    public void Progress(JobState state) => OnProgress?.Invoke(state);
}
