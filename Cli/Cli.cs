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

    /// 数值参数的校验（纯函数，便于单测）：null = 合法；非 null = 给用户看的错误
    public static string? NumberArgError(string key, string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;                  // 没给就是不覆盖
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out _)
            ? null
            : I18n.T("cli.badNumber", "--" + key, raw);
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

    public static int Run(string[] args, EngineRuntime runtime, Func<S3Config, IObjectStore>? createStore = null)
    {
        createStore ??= cfg => new S3ObjectStore(cfg);
        // 解析交给 System.CommandLine（轮子）：选项表 / --help / 未知选项 / 退出码都由它保证；
        // 这里只把它给的 ParseResult 转成老的 Get/Int/flags 视图，业务代码一行不用改。
        var inv = CliInvocation.Parse(args);
        if (inv.HelpRequested) return 0;
        if (inv.Errors.Count > 0)
        {
            foreach (var e in inv.Errors) Console.WriteLine(I18n.T("cli.badOption", e));
            return 2;
        }
        var opt = inv.Values;
        var flags = inv.Flags;
        string mode = inv.Mode;
        string Get(string k, string d = null) => opt.TryGetValue(k, out var v) && v != null ? v : d;
        int Int(string k, int d) => int.TryParse(Get(k), out var v) ? v : d;

        // 数值参数严格校验：以前 --vol-mb abc / 99999999999 会被 int.TryParse 静默吃掉 → 变成“不分卷”
        foreach (var numKey in new[] { "level", "threads", "part-mb", "up-threads", "vol-mb", "shards" })
        {
            var bad = NumberArgError(numKey, Get(numKey));
            if (bad != null) { Console.WriteLine(bad); return 2; }
        }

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
                    var gi = string.IsNullOrWhiteSpace(giPath) ? null : GitIgnoreSupport.Load(runtime.Files, giPath);
                    if (gi != null)
                    {
                        Console.WriteLine("gitignore: " + gi);
                        foreach (var w in gi.Warnings.Take(3)) Console.WriteLine(I18n.T("cli.hint", w));
                    }
                    WarnNoBench(Get("src"));
                    var job = Engine.StartArchive(new ArchiveRequest
                    {
                        Runtime = runtime,
                        Source = Get("src"),
                        DestDir = Get("dest"),
                        Level = Int("level", 3),
                        Threads = Int("threads", 0),
                        OutFileName = Get("name"),
                        VolumeMb = Int("vol-mb", 0),
                        Manifest = flags.Contains("manifest"),
                        ManifestFormat = Get("manifest-format"),
                        IncludeTopDir = flags.Contains("with-top-dir"),
                        GitIgnorePath = giPath,
                        Shards = Int("shards", 0),
                        Pack = Get("pack", "single"),
                    });
                    return Wait(job, () =>
                    {
                        if (!flags.Contains("verify")) return 0;
                        var res = job.Result!;
                        bool t = Engine.Verify(runtime, res.Volumes.Count > 0 ? res.Volumes[0] : res.Final, res.Volumes);
                        Console.WriteLine(I18n.T("cli.verify", t ? "OK" : "FAIL"));
                        return t ? 0 : 2;
                    });
                }
                case "backup":
                {
                    var cfg = Settings.Load(Get("profile"));
                    var s3 = createStore(cfg);
                    Console.WriteLine(I18n.T("cli.storage", cfg.Describe()));
                    bool mp = string.Equals(Get("mode"), "multipart", StringComparison.OrdinalIgnoreCase);
                    var giPath2 = Get("gitignore") ?? Get("gitignore-path");
                    var gi2 = string.IsNullOrWhiteSpace(giPath2) ? null : GitIgnoreSupport.Load(runtime.Files, giPath2);
                    if (gi2 != null) Console.WriteLine("gitignore: " + gi2);
                    WarnNoBench(Get("src"));
                    var job = Engine.StartArchive(new ArchiveRequest
                    {
                        Runtime = runtime,
                        Source = Get("src"),
                        Level = Int("level", 3),
                        Threads = Int("threads", 0),
                        Storage = s3,
                        Key = Get("key"),
                        PartMb = Int("part-mb", 0),
                        Multipart = mp,
                        UpThreads = Int("up-threads", 4),
                        Manifest = flags.Contains("manifest"),
                        ManifestFormat = Get("manifest-format"),
                        VolumeMb = Int("vol-mb", 0),
                        GitIgnorePath = giPath2,
                        Pack = Get("pack", "single"),
                    });
                    return Wait(job, () => 0);
                }
                case "extract":
                {
                    var job = Engine.StartExtract(new ExtractRequest
                    {
                        Runtime = runtime,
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
                    var s3 = createStore(cfg);
                    Console.WriteLine(I18n.T("cli.storage", cfg.Describe()));
                    var job = Engine.StartExtract(new ExtractRequest
                    {
                        Runtime = runtime,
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
                  case "head":
                  {
                      var cfgH = Settings.Load(Get("profile"));
                      var keyH = Get("key");
                      if (string.IsNullOrWhiteSpace(keyH)) { Console.WriteLine(I18n.T("cli.needKey")); return 2; }
                      var s3h = createStore(cfgH);
                      var kh = s3h.ResolveKey(keyH);
                      var (ct, cd, len) = s3h.Head(kh);
                      Console.WriteLine(I18n.T("cli.headLine", kh.Value, ct, cd, Fmt.Human(len)));
                      return 0;
                  }
                  case "fixmeta":
                  {
                      var cfgF = Settings.Load(Get("profile"));
                      var keyF = Get("key");
                      if (string.IsNullOrWhiteSpace(keyF)) { Console.WriteLine(I18n.T("cli.needKey")); return 2; }
                      var s3f = createStore(cfgF);
                      var keyFObj = s3f.ResolveKey(keyF);
                      var vols = s3f.VolumeKeys(keyFObj);
                      var targets = vols.Count > 0 ? vols : new List<ObjectKey> { keyFObj };
                      foreach (var t in targets)
                      {
                          s3f.SetMeta(t);
                          Console.WriteLine(I18n.T("cli.metaFixed", t.Value, UploadMeta.ContentType(t.Value)));
                      }
                      return 0;
                  }
                case "s3get":
                {
                    var cfg = Settings.Load(Get("profile"));
                    var s3 = createStore(cfg);
                    var keyObj = s3.ResolveKey(Get("key"));
                    var (stream, len) = s3.OpenRead(keyObj);
                    var outFile = Get("out");
                    using (var fs = File.Create(outFile)) stream.CopyTo(fs);
                    stream.Dispose();
                    Console.WriteLine($"GET {keyObj.Value} → {outFile}  {new FileInfo(outFile).Length} B (stat {len})");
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
                    using var up2 = createStore(cfg);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var keyUp = up2.ResolveKey(Get("key"));
                    var (bytes, parts) = up2.UploadMultipart(file, keyUp, partMb, up, (b, n) =>
                        Console.WriteLine(I18n.T("cli.uploaded", b / 1048576.0, n)), CancellationToken.None);
                    Console.WriteLine(I18n.T("cli.s3done", cfg.Bucket, up2.FullKey(keyUp), bytes / 1048576.0, parts, sw.Elapsed.TotalSeconds));
                    return 0;
                }
                case "s3test":
                {
                    var cfg = Settings.Load(Get("profile"));
                    Console.WriteLine(I18n.T("cli.storage", cfg.Describe()));
                    var s3 = createStore(cfg);
                    ObjectKey key = s3.ResolveKey(Get("key", "test/hello.txt"));
                    try
                    {
                        var body = System.Text.Encoding.UTF8.GetBytes("hello " + DateTime.Now.Ticks);
                        using (var w = s3.OpenWrite(key)) { w.Write(body, 0, body.Length); w.Flush(); w.Complete(); }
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
        if (!done.Ok) { Console.WriteLine(I18n.T("cli.fail", done.Error)); return ExitCodeFor(done); }
        return after();
    }

    /// CLI 退出码的唯一映射：成功 0 / 取消 130 / 其他失败 1。
    public static int ExitCodeFor(JobResult r)
        => r.Ok ? 0 : r.Failure?.Kind == JobErrorKind.Cancelled ? 130 : 1;


}
