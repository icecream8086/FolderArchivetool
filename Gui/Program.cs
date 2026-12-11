using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FolderArchiver;

static class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int dwProcessId);
    const int ATTACH_PARENT_PROCESS = -1;

    // Win11：让原生控件（滚动条/标签条/编辑框边框）进深色模式
    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    static extern int SetPreferredAppMode(int appMode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    static extern void FlushMenuThemes();

    public static string CrashLog => Path.Combine(Path.GetTempPath(), "fa-crash.log");


    /// zh/en 键不对齐就在日志里喊一声（缺键会静默回退中文，越晚发现越难查）
    static void WarnOnKeyDrift()
    {
        try
        {
            var drift = I18n.KeyDrift();
            if (drift.Count > 0) AppLog.Warn("i18n 键不对齐（" + drift.Count + "）：" + string.Join(", ", drift.Take(10)));
        }
        catch { }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && (args[0] == "--cli" || args[0] == "/cli"))
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            try { AppLog.Init(Settings.LoadLog()); AppLog.Info("CLI 启动：" + string.Join(" ", args)); } catch { }
            if (args.Length > 1 && args[1] == "numtest") return SelfTest.RunNumTest();
            WarnOnKeyDrift();
            var code = Cli.Run(args.Skip(1).ToArray());
            Console.Out.Flush();
            return code;
        }

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            try { File.AppendAllText(CrashLog, DateTime.Now + " UNHANDLED: " + e.ExceptionObject + Environment.NewLine); } catch { }
        };
        Application.ThreadException += (s, e) =>
        {
            try { File.AppendAllText(CrashLog, DateTime.Now + " THREAD: " + e.Exception + Environment.NewLine); } catch { }
            MessageBox.Show(e.Exception.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        try
        {
            WarnOnKeyDrift();
        ApplicationConfiguration.Initialize();

            try { AppLog.Init(Settings.LoadLog()); AppLog.Info("GUI 启动 · 日志级别 " + AppLog.Level + " · 文件 " + AppLog.Path); } catch { }

            // 2 = ForceDark, 1 = AllowDark, 0 = Default
            try
            {
                var ui = Settings.LoadUi();
                Theme.Load(ui.Theme, ui.FontScale);
                // .NET 9+ 官方开关：让原生控件（标签条/滚动条/编辑框）跟随深色
                Application.SetColorMode(Theme.IsDark ? SystemColorMode.Dark : SystemColorMode.Classic);
                if (Theme.IsDark) { SetPreferredAppMode(2); FlushMenuThemes(); }
            }
            catch { }

            Application.Run(new MainForm());
            return 0;
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(CrashLog, DateTime.Now + " STARTUP: " + ex + Environment.NewLine); } catch { }
            AppLog.Error("启动失败", ex);
            MessageBox.Show(ex.Message, "Startup error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}