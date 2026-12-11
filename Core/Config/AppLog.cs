using System;
using System.IO;
using Serilog;
using Serilog.Events;

namespace FolderArchiver;

/// 统一日志：Serilog 落文件（可轮转），级别只在 archiver.toml 里配
public static class AppLog
{
    public static LogEventLevel Level { get; private set; } = LogEventLevel.Information;
    public static string Path { get; private set; } = "";
    public static bool Enabled => !string.IsNullOrWhiteSpace(Path);

    static ILogger logger = Serilog.Core.Logger.None;

    public static void Init(LogSettings st)
    {
        Level = ParseLevel(st.Level);
        Path = ResolvePath(st.Path);

        var cfg = new LoggerConfiguration().MinimumLevel.Is(Level);
        if (Enabled)
        {
            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            cfg = cfg.WriteTo.File(
                Path,
                rollingInterval: st.Rolling switch
                {
                    "hour" => RollingInterval.Hour,
                    "day" => RollingInterval.Day,
                    "month" => RollingInterval.Month,
                    "size" => RollingInterval.Infinite,
                    _ => RollingInterval.Infinite,
                },
                fileSizeLimitBytes: st.Rolling == "size" ? Math.Max(1, st.MaxMb) * 1024L * 1024L : null,
                rollOnFileSizeLimit: st.Rolling == "size",
                retainedFileCountLimit: st.Retained > 0 ? st.Retained : (int?)null,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}");
        }

        logger = cfg.CreateLogger();
        Log.Logger = logger;
    }

    static string ResolvePath(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return "";
        return System.IO.Path.IsPathRooted(p) ? p : System.IO.Path.Combine(AppContext.BaseDirectory, p);
    }

    static LogEventLevel ParseLevel(string s)
        => Enum.TryParse<LogEventLevel>(s, true, out var lv) ? lv : LogEventLevel.Information;

    public static void Write(LogEventLevel lv, string msg, Exception ex = null)
    {
        try { logger.Write(lv, ex, msg); } catch { }
    }

    public static void Verbose(string m) => Write(LogEventLevel.Verbose, m);
    public static void Debug(string m) => Write(LogEventLevel.Debug, m);
    public static void Info(string m) => Write(LogEventLevel.Information, m);

    /// 界面（日志框）订阅：算法状态、测机器进度这类“用户该看见”的东西走这里，
    /// 引擎的细碎日志仍只进文件
    public static Action<string>? Ui;
    public static bool EchoUiToConsole;      // CLI 模式下同时打到控制台

    /// 用户可见的一行：写日志文件 + 推给界面/控制台
    public static void UiLine(string m)
    {
        Write(LogEventLevel.Information, m);
        try { Ui?.Invoke(m); } catch { }
        if (EchoUiToConsole) { try { Console.WriteLine(m); } catch { } }
    }
    public static void Warn(string m) => Write(LogEventLevel.Warning, m);
    public static void Error(string m, Exception ex = null) => Write(LogEventLevel.Error, m, ex);
    public static void Fatal(string m, Exception ex = null) => Write(LogEventLevel.Fatal, m, ex);

    public static void Close()
    {
        try { (logger as IDisposable)?.Dispose(); } catch { }
    }
}

public sealed class LogSettings
{
    public string Level = "Information";     // Verbose|Debug|Information|Warning|Error|Fatal
    public string Path = "logs/FolderArchiver.log"; // 相对路径 = exe 同目录；留空 = 不写文件
    public string Rolling = "day";           // hour|day|month|size|none
    public int MaxMb = 10;                   // rolling = size 时单片上限
    public int Retained = 7;                 // 保留文件数
}