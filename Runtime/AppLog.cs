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

    public static void Write(LogEventLevel lv, string msg, Exception? ex = null)
    {
        try { logger.Write(lv, ex, msg); } catch { }
    }

    public static void Verbose(string m) => Write(LogEventLevel.Verbose, m);
    public static void Debug(string m) => Write(LogEventLevel.Debug, m);
    public static void Info(string m) => Write(LogEventLevel.Information, m);

    public static void Warn(string m) => Write(LogEventLevel.Warning, m);
    public static void Error(string m, Exception? ex = null) => Write(LogEventLevel.Error, m, ex);
    public static void Fatal(string m, Exception? ex = null) => Write(LogEventLevel.Fatal, m, ex);

    public static void Close()
    {
        try { (logger as IDisposable)?.Dispose(); } catch { }
    }
}
