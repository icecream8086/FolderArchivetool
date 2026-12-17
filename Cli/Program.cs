using System;
using System.IO;
using System.Reflection;
using FolderArchiver;

// 真正意义上的 CLI：控制台程序，stdout/stderr 天然可用，不会出现 GUI 弹窗。
// 用法：FolderArchiver.Cli <archive|backup|extract|restore|s3test|s3mp|s3get|verify|showconfig|benchmark> [选项]
// 每个子命令都有 --help（由 System.CommandLine 生成）。
Console.OutputEncoding = System.Text.Encoding.UTF8;

try { AppLog.Init(Settings.LoadLog()); AppLog.Info("CLI 启动：" + string.Join(" ", args)); } catch { }

try
{
    var drift = I18n.KeyDrift();
    if (drift.Count > 0) AppLog.Warn("i18n 键不对齐（" + drift.Count + "）：" + string.Join(", ", drift.Take(10)));
}
catch { }

if (args.Length == 0)
{
    Console.WriteLine(I18n.T("cli.usage"));
    return 0;
}

try
{
    var runtime = new EngineRuntime
    {
        Tools = new ProcessToolRunner(),
        Files = new SystemFileSystem(),
        Reporter = new AppLogReporter { EchoUiToConsole = true },
        Benchmark = new BenchService(),
        Executor = new ThreadJobExecutor(),
        CacheRoot = Settings.CacheRoot(),
        Clock = TimeProvider.System,
    };
    return Cli.Run(args, runtime, cfg => new S3ObjectStore(cfg));
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "fa-cli-crash.log"), DateTime.Now + " CLI: " + ex + Environment.NewLine); } catch { }
    return 2;
}
