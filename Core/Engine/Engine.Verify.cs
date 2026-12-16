using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace FolderArchiver;

public static partial class Engine
{
    /// 校验：单文件用 zstd -t；分卷则把各卷拼成一条流喂 zstd -dc（帧校验 + 退出码）
    public static bool Verify(EngineRuntime runtime, string archive, IReadOnlyList<string> volumes = null)
    {
        if (volumes != null && volumes.Count > 0)
        {
            using var p = runtime.Tools.Start(new ToolLaunch("zstd.exe", null, new[] { "-dc", "-q" }, null, true, true, true));
            var drain = runtime.Executor.StartThread(() =>
            {
                try { var buf = new byte[1 << 16]; while (p.StandardOutput.Read(buf, 0, buf.Length) > 0) { } } catch { }
            }, "fa-verify-drain");
            try
            {
                using var src = new ConcatStream(runtime.Files, volumes);
                var buf = new byte[1 << 20];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) p.StandardInput.Write(buf, 0, n);
                p.StandardInput.Flush();
                p.StandardInput.Close();
            }
            catch { try { p.Kill(true); } catch { } return false; }
            p.WaitForExit();
            drain.Join(2000);
            return p.ExitCode == 0;
        }

        using var p2 = runtime.Tools.Start(new ToolLaunch("zstd.exe", null, new[] { "--no-progress", "-t", archive }, null, true, true, false));
        p2.StandardOutput.CopyTo(Stream.Null);
        p2.StandardError.ReadToEnd();
        p2.WaitForExit();
        return p2.ExitCode == 0;
    }
}