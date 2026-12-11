using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace FolderArchiver;

public static class Cli
{
    sealed class TeeWriter : TextWriter
    {
        readonly TextWriter a, b;
        public TeeWriter(TextWriter x, TextWriter y) { a = x; b = y; }
        public override System.Text.Encoding Encoding => a.Encoding;
        // 退出时控制台/日志可能已被关闭，任何一侧出错都不该让进程崩掉
        public override void Write(char c) { try { a.Write(c); } catch { } try { b.Write(c); } catch { } }
        public override void Write(string? s) { try { a.Write(s); } catch { } try { b.Write(s); } catch { } }
        public override void WriteLine(string? s) { try { a.WriteLine(s); } catch { } try { b.WriteLine(s); } catch { } }
        public override void Flush() { try { a.Flush(); } catch { } try { b.Flush(); } catch { } }
    }

    /// 源卷没有机器基准时提醒一次（stderr 风格，但走普通输出，免得被当错误）
    static void WarnNoBench(string src)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(src) || Bench.CoversSource(src)) return;
            string vol;
            try
            {
                var full = Path.GetFullPath(src);
                vol = full.StartsWith(@"\\", StringComparison.Ordinal)
                    ? (full.Split('\\').Skip(2).FirstOrDefault() ?? "UNC")
                    : (Path.GetPathRoot(full)?.TrimEnd('\\') ?? full);
            }
            catch { vol = src; }
            Console.WriteLine(I18n.T("bench.needForVolume", vol));
        }
        catch { }
    }

    public static int Run(string[] args)
    {
        // POSIX 实用工具语法：显式 spec 表 + 严格错误（未知选项/缺参数都报错，不静默猜）
        var spec = CliOptionSpec.Build();
        var parsed = PosixArgs.Parse(args, spec.ByName, spec.Shorts);
        if (parsed.Error != null)
        {
            Console.WriteLine(I18n.T("cli.badOption", parsed.Error));
            Console.WriteLine(I18n.T("cli.usage"));
            return 2;
        }
        var opt = parsed.Values;
        var flags = parsed.Flags;
        string mode = opt.TryGetValue("cli", out var m0) && !string.IsNullOrEmpty(m0)
            ? m0!
            : (parsed.Operands.Count > 0 ? parsed.Operands[0] : "help");
        string Get(string k, string d = null) => opt.TryGetValue(k, out var v) ? v : d;
        int Int(string k, int d) => int.TryParse(Get(k), out var v) ? v : d;


        AppLog.EchoUiToConsole = true;      // 算法状态在命令行也看得见
        // CLI 也要按 toml 的语言设置走
        try { I18n.SetLanguage(Settings.LoadUi().Language); } catch { }

        var logPath = Get("log");
        StreamWriter? log = null;
        if (!string.IsNullOrEmpty(logPath))
        {
            log = new StreamWriter(logPath, false, System.Text.Encoding.UTF8) { AutoFlush = true };
            Console.SetOut(new TeeWriter(Console.Out, log));
        }

        try
        {
            Console.WriteLine(I18n.T("cli.cmdline", string.Join(" ", args)));
            switch (mode)
            {
                case "benchmark":
                {
                    var dir = Get("src") ?? Get("dest");
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    {
                        Console.WriteLine(I18n.T("cli.needSrc"));
                        return 2;
                    }
                    bool full = flags.Contains("full");
                    Console.WriteLine(I18n.T("bench.running", full ? I18n.T("bench.full") : I18n.T("bench.light")));
                    var d = Bench.Probe(dir, full, w => Console.WriteLine(I18n.T("cli.hint", w)));
                    if (d.Error.Length > 0)
                    {
                        Console.WriteLine(d.Error);
                        Console.WriteLine(I18n.T("bench.notSaved", Bench.FilePath));
                        return 2;
                    }
                    Bench.Save(d);
                    Console.WriteLine(I18n.T("bench.head"));
                    foreach (var kv in d.Tau.OrderBy(x => x.Key))
                        Console.WriteLine($"    {kv.Key,3}  {kv.Value,8:N1}");
                    Console.WriteLine(I18n.T("bench.summary", d.Tau.Count > 0 ? Math.Round(d.Tau.Values.Min(), 1) : 0, d.Knee,
                        d.RSeqMbS, d.SpawnTarMs, d.SpawnZstdMs));
                    foreach (var kv in d.Zstd.OrderBy(x => x.Key))
                        Console.WriteLine($"    L{kv.Key,-2} stream {kv.Value.StreamMbS,7:N1} MB/s · lane {kv.Value.LaneMbS,6:N1} MB/s · ratio {kv.Value.Ratio:P0}");
                    Console.WriteLine(I18n.T("bench.rec", d.BestK(5000, Math.Min(16, d.Cores + 4), d.SpawnTarMs + d.SpawnZstdMs, 4), Bench.FilePath));
                    return 0;
                }
                case "archive":
                {
                    var giPath = Get("gitignore") ?? Get("gitignore-path");
                    var gi = string.IsNullOrWhiteSpace(giPath) ? null : GitIgnoreSupport.Load(giPath);
                    if (gi != null)
                    {
                        Console.WriteLine("gitignore: " + gi + (gi.Patterns.Count > 0 ? " → " + string.Join(", ", gi.Patterns.Take(6)) : ""));
                        foreach (var w in gi.Warnings.Take(3)) Console.WriteLine(I18n.T("cli.hint", w));
                    }
                    WarnNoBench(Get("src"));
                    var job = Engine.StartArchive(new ArchiveRequest
                    {
                        Source = Get("src"),
                        DestDir = Get("dest"),
                        Level = Int("level", 3),
                        Threads = Int("threads", 0),
                        Excludes = Get("exclude"),
                        OutFileName = Get("name"),
                        VolumeMb = Int("vol-mb", 0),
                        Manifest = flags.Contains("manifest"),
                        ManifestFormat = Get("manifest-format"),
                        IncludeTopDir = flags.Contains("with-top-dir"),
                        ExtraExcludes = gi?.Patterns,
                        Shards = Int("shards", 0),
                        Pack = Get("pack", "single"),
                    });
                    return Wait(job, () =>
                    {
                        if (!flags.Contains("verify")) return 0;
                        var res = job.Result!;
                        bool t = Verify(res.Volumes.Count > 0 ? res.Volumes[0] : res.Final, res.Volumes);
                        Console.WriteLine(I18n.T("cli.verify", t ? "OK" : "FAIL"));
                        return t ? 0 : 2;
                    });
                }
                case "backup":
                {
                    var cfg = Settings.Load(Get("profile"));
                    var s3 = new Storage(cfg);
                    Console.WriteLine(I18n.T("cli.storage", cfg.Describe()));
                    bool mp = string.Equals(Get("mode"), "multipart", StringComparison.OrdinalIgnoreCase);
                    var giPath2 = Get("gitignore") ?? Get("gitignore-path");
                    var gi2 = string.IsNullOrWhiteSpace(giPath2) ? null : GitIgnoreSupport.Load(giPath2);
                    if (gi2 != null) Console.WriteLine("gitignore: " + gi2);
                    WarnNoBench(Get("src"));
                    var job = Engine.StartArchive(new ArchiveRequest
                    {
                        Source = Get("src"),
                        Level = Int("level", 3),
                        Threads = Int("threads", 0),
                        Excludes = Get("exclude"),
                        Storage = s3,
                        Key = Get("key"),
                        PartMb = Int("part-mb", 0),
                        Multipart = mp,
                        UpThreads = Int("up-threads", 4),
                        Manifest = flags.Contains("manifest"),
                        ManifestFormat = Get("manifest-format"),
                        VolumeMb = Int("vol-mb", 0),
                        ExtraExcludes = gi2?.Patterns,
                        Pack = Get("pack", "single"),
                    });
                    return Wait(job, () => 0);
                }
                case "extract":
                {
                    var job = Engine.StartExtract(new ExtractRequest
                    {
                        ArchivePath = Get("arc"),
                        OutDir = Get("out"),
                        Subdir = flags.Contains("subdir"),
                        StripTop = flags.Contains("strip"),
                    });
                    return Wait(job, () => 0);
                }
                case "restore":
                {
                    var cfg = Settings.Load(Get("profile"));
                    var s3 = new Storage(cfg);
                    Console.WriteLine(I18n.T("cli.storage", cfg.Describe()));
                    var job = Engine.StartExtract(new ExtractRequest
                    {
                        OutDir = Get("out"),
                        Subdir = flags.Contains("subdir"),
                        StripTop = flags.Contains("strip"),
                        Storage = s3,
                        Key = Get("key"),
                    });
                    return Wait(job, () => 0);
                }
                case "showconfig":
                {
                    var b = Settings.LoadAll(Get("profile"));
                    Console.WriteLine("toml : " + Settings.TomlPath);
                    Console.WriteLine("bench: " + Bench.FilePath + (File.Exists(Bench.FilePath) ? "" : "（还没有，点“测机器”生成）"));
                    Console.WriteLine("cache: " + Settings.CacheRoot());
                    Console.WriteLine("pack : " + b.Ui.Pack + " · extract: " + b.Ui.Extract);
                    Console.WriteLine("log  : " + b.Log.Path + " (" + b.Log.Level + ")");
                    return 0;
                }
                case "s3get":
                {
                    var cfg = Settings.Load(Get("profile"));
                    var s3 = new Storage(cfg);
                    var (stream, len) = s3.OpenRead(Get("key"));
                    var outFile = Get("out");
                    using (var fs = File.Create(outFile)) stream.CopyTo(fs);
                    stream.Dispose();
                    Console.WriteLine($"GET {Get("key")} → {outFile}  {new FileInfo(outFile).Length} B (stat {len})");
                    return 0;
                }
                case "s3mp":
                {
                    var cfg = Settings.Load(Get("profile"));
                    Console.WriteLine(I18n.T("cli.storage", cfg.Describe()));
                    var file = Get("file");
                    if (string.IsNullOrEmpty(file) || !File.Exists(file)) { Console.WriteLine(I18n.T("cli.needFile")); return 1; }
                    int partMb = Int("part-mb", cfg.PartSizeMb);
                    int up = Int("up-threads", 4);
                    Console.WriteLine(I18n.T("cli.parts", partMb, up, new FileInfo(file).Length / 1048576.0));
                    using var up2 = new MultipartUploader(cfg);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var (bytes, parts) = up2.Upload(file, Get("key"), partMb, up, (b, n) =>
                        Console.WriteLine(I18n.T("cli.uploaded", b / 1048576.0, n)), CancellationToken.None);
                    Console.WriteLine(I18n.T("cli.s3done", cfg.Bucket, up2.ObjectKey(Get("key")), bytes / 1048576.0, parts, sw.Elapsed.TotalSeconds));
                    return 0;
                }
                case "s3test":
                {
                    var cfg = Settings.Load(Get("profile"));
                    Console.WriteLine(I18n.T("cli.storage", cfg.Describe()));
                    var s3 = new Storage(cfg);
                    string key = Get("key", "test/hello.txt");
                    try
                    {
                        var body = System.Text.Encoding.UTF8.GetBytes("hello " + DateTime.Now.Ticks);
                        using (var w = s3.OpenWrite(key)) { w.Write(body, 0, body.Length); }
                        Console.WriteLine("PUT ok bytes=" + body.Length);
                        Console.WriteLine("EXISTS ok=" + s3.Exists(key));
                        var (stream, len) = s3.OpenRead(key);
                        var ms = new MemoryStream();
                        stream.CopyTo(ms);
                        Console.WriteLine("GET ok len=" + ms.Length + " (stat " + len + ")");
                        stream.Dispose();
                        s3.Delete(key);
                        Console.WriteLine("DELETE ok");
                        return 0;
                    }
                    catch (Exception ex) { Console.WriteLine(I18n.T("cli.s3testFail", ex.Message)); return 1; }
                }
                default:
                    Console.WriteLine(I18n.T("cli.usage"));
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(I18n.T("e.failed", ex.Message));
            if (flags.Contains("debug")) Console.WriteLine(ex.ToString());
            return 1;
        }
        finally { log?.Dispose(); }
    }

    static int Wait(Job job, Func<int> after)
    {
        Console.WriteLine(I18n.T("cli.src", job.DisplaySource));
        Console.WriteLine(I18n.T("cli.dest", job.Final));
        if (!string.IsNullOrEmpty(job.PlanNote)) Console.WriteLine(job.PlanNote);
        job.Completion.GetAwaiter().GetResult();
        var done = job.Result!;
        Console.WriteLine(I18n.T("cli.done", done.Final, Fmt.Human(done.Bytes), done.Entries, done.Seconds));
        foreach (var w in done.Warnings.Take(3)) Console.WriteLine(I18n.T("cli.warn", w));
        if (done.Manifest != "") Console.WriteLine(I18n.T("cli.manifest", done.Manifest));
        if (!done.Ok) { Console.WriteLine(I18n.T("cli.fail", done.Error)); return 1; }
        return after();
    }


    /// 校验：单文件用 zstd -t；分卷则把各卷拼成一条流喂 zstd -dc（帧校验 + 退出码）
    public static bool Verify(string archive, IReadOnlyList<string> volumes = null)
    {
        if (volumes != null && volumes.Count > 0)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Engine.ZstdExe())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-dc");
            psi.ArgumentList.Add("-q");
            var p = System.Diagnostics.Process.Start(psi)!;
            var drain = new System.Threading.Thread(() =>
            {
                try { var buf = new byte[1 << 16]; while (p.StandardOutput.BaseStream.Read(buf, 0, buf.Length) > 0) { } } catch { }
            }) { IsBackground = true };
            drain.Start();
            try
            {
                using var src = new ConcatStream(volumes);
                var buf = new byte[1 << 20];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) p.StandardInput.BaseStream.Write(buf, 0, n);
                p.StandardInput.BaseStream.Flush();
                p.StandardInput.Close();
            }
            catch { try { p.Kill(true); } catch { } return false; }
            p.WaitForExit();
            drain.Join(2000);
            return p.ExitCode == 0;
        }

        var psi2 = new System.Diagnostics.ProcessStartInfo(Engine.ZstdExe())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "--no-progress", "-t", archive }) psi2.ArgumentList.Add(a);
        var p2 = System.Diagnostics.Process.Start(psi2)!;
        p2.StandardOutput.ReadToEnd();
        p2.StandardError.ReadToEnd();
        p2.WaitForExit();
        return p2.ExitCode == 0;
    }
}