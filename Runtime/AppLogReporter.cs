namespace FolderArchiver;

/// 把 Engine 的报告出口接到现有 Serilog AppLog（GUI 仍通过 AppLog.Ui 订阅）。
public sealed class AppLogReporter : IJobReporter
{
    public void Info(string message) => AppLog.Info(message);
    public void Warn(string message) => AppLog.Warn(message);
    public void Error(string message, Exception? ex = null) => AppLog.Error(message, ex);
    public void UiLine(string message) => AppLog.UiLine(message);
}
