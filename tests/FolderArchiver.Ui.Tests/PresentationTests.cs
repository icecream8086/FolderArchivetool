using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 第 10 条：交互层拆出的 UiOptions / JobRequestBuilder / JobController 纯测试。
public class PresentationTests
{
    sealed class FakeProcess : IToolProcess
    {
        readonly byte[] output;
        public FakeProcess(byte[] output) => this.output = output;
        public Stream StandardInput => new MemoryStream();
        public Stream StandardOutput => new MemoryStream(output);
        public StreamReader StandardError => new StreamReader(new MemoryStream());
        public bool HasExited => true;
        public int ExitCode => 0;
        public bool WaitForExit(int milliseconds) => true;
        public void WaitForExit() { }
        public void Kill(bool entireProcessTree) { }
        public void Dispose() { }
    }

    sealed class FakeRunner : IToolRunner
    {
        public readonly List<ToolLaunch> Launches = new();
        readonly string output;
        public FakeRunner(string output = "") => this.output = output;
        public string Resolve(string tool, string? systemFallback = null) => tool;
        public IToolProcess Start(ToolLaunch launch)
        {
            Launches.Add(launch);
            return new FakeProcess(Encoding.UTF8.GetBytes(output));
        }
    }

    sealed class SilentReporter : IJobReporter
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
        public void UiLine(string message) { }
        public void Progress(JobState state) { }
    }

    sealed class EmptyBenchmark : IBenchmark
    {
        public BenchData LoadFor(string srcDir) => new();
        public void Learn(int files, long bytes, double seconds, int shards, int level, string? srcDir = null) { }
    }

    sealed class InlineExecutor : IJobExecutor
    {
        public IJobWorker StartThread(Action work, string name, bool background = true) { work(); return new Done(); }
        public Task Run(Action work) { work(); return Task.CompletedTask; }
        public Task Run(Func<Task> work) => work();
        public void Sleep(int milliseconds) { }
        sealed class Done : IJobWorker
        {
            public bool IsAlive => false;
            public void Join(int millisecondsTimeout) { }
            public void Dispose() { }
        }
    }

    sealed class FakeStore : IObjectStore
    {
        public string LocationPrefix => "s3://b/";
        public int DefaultPartMb => 8;
        public ObjectKey ResolveKey(string input) => ObjectKey.Parse(input.TrimStart('/'));
        public string FullKey(ObjectKey key) => "p/" + key.Value;
        public (Stream stream, long Length) OpenRead(ObjectKey key) => throw new NotSupportedException();
        public IUploadSink OpenWrite(ObjectKey key, int partMb = 0, int bufferSize = 8 << 20) => throw new NotSupportedException();
        public (long Bytes, int Parts) UploadMultipart(string localPath, ObjectKey key, int partMb, int threads, Action<long, int>? progress, CancellationToken ct) => throw new NotSupportedException();
        public bool Exists(ObjectKey key) => false;
        public void Delete(ObjectKey key) { }
        public List<ObjectKey> VolumeKeys(ObjectKey key, int max = 100000) => new();
        public ObjectHead Head(ObjectKey key) => throw new NotSupportedException();
        public void SetMeta(ObjectKey key) => throw new NotSupportedException();
        public void Dispose() { }
    }

    sealed class FixedClock : TimeProvider
    {
        readonly DateTimeOffset now;
        public FixedClock(DateTimeOffset now) => this.now = now;
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    static EngineRuntime Runtime(FakeRunner? runner = null, TimeProvider? clock = null) => new()
    {
        Tools = runner ?? new FakeRunner(),
        Files = new SystemFileSystem(),
        Reporter = new SilentReporter(),
        Benchmark = new EmptyBenchmark(),
        Executor = new InlineExecutor(),
        Clock = clock ?? new FixedClock(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero)),
    };

    [Fact]
    public void UiOptions_RoundTrip()
    {
        Assert.Equal(-1, UiOptions.Level(0));
        Assert.Equal(19, UiOptions.Level(5));
        Assert.Equal("fair", UiOptions.PackValue(1));
        Assert.Equal(2, UiOptions.PackIndex("auto"));
        Assert.Equal("parallel", UiOptions.ExtractValue(1));
        Assert.Equal(1, UiOptions.ExtractIndex("parallel"));
        Assert.Equal("both", UiOptions.MfValue(2));
        Assert.Equal(2, UiOptions.MfIndex("both"));
    }

    [Fact]
    public void PathText_HandlesTrailingSeparatorAndRoot()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        Assert.Equal("", PathText.ParentDir(root));
        Assert.Equal("", PathText.Leaf(root));
        var tree = Path.Combine(root, "fa-presentation", "tree");
        Assert.Equal(Path.Combine(root, "fa-presentation"), PathText.ParentDir(tree + Path.DirectorySeparatorChar));
        Assert.Equal("tree", PathText.Leaf(tree + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void BuildArchive_AutoFillsDestination_WithTrailingSlashSource()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var tree = Path.Combine(root, "fa-presentation", "tree");
        var runtime = Runtime();
        var plan = JobRequestBuilder.BuildArchive(new ArchiveFormInput
        {
            Source = tree + Path.DirectorySeparatorChar,
            Destination = "",
            Level = 9, Threads = 4, VolumeMb = 64, Manifest = true, ManifestFormat = "json", IncludeTopDir = true, Pack = "fair",
        }, runtime);
        Assert.Equal(Path.Combine(root, "fa-presentation"), plan.Destination);
        Assert.Equal(plan.Destination, plan.Request.DestDir);
        Assert.Equal(tree, plan.Request.Source);
        Assert.Equal(9, plan.Request.Level);
        Assert.Equal("fair", plan.Request.Pack);
        Assert.Same(runtime, plan.Request.Runtime);
    }

    [Fact]
    public void BuildExtract_DefaultsOutDir_ToArchiveParent()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var dir = Path.Combine(root, "fa-presentation-extract");
        var arc = Path.Combine(dir, "x.tar.zst");
        var runtime = Runtime();
        var plan = JobRequestBuilder.BuildExtract(new ExtractFormInput { ArchivePath = arc, OutDir = "", Subdir = false }, runtime);
        Assert.Equal(dir, plan.OutDir);
        Assert.Equal(dir, plan.Request.OutDir);
        Assert.False(plan.StripTop);
    }

    [Fact]
    public void BuildExtract_Subdir_UsesToolRunnerForTopLevel()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var arc = Path.Combine(root, "fa-presentation-extract", "x.tar.zst");
        var runner = new FakeRunner("top/\n");
        var plan = JobRequestBuilder.BuildExtract(new ExtractFormInput { ArchivePath = arc, OutDir = "out", Subdir = true }, Runtime(runner));
        Assert.True(plan.StripTop);
        Assert.True(plan.Request.StripTop);
        var launch = Assert.Single(runner.Launches);
        Assert.Equal("tar.exe", launch.Tool);
        Assert.Contains("-tf", launch.Args);
        Assert.Contains(arc, launch.Args);
    }

    [Fact]
    public void BuildBackup_AutoKey_UsesInjectedClock_AndNormalizesSource()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var tree = Path.Combine(root, "fa-presentation", "tree");
        var store = new FakeStore();
        var runtime = Runtime();
        var plan = JobRequestBuilder.BuildBackup(new BackupFormInput
        {
            Source = tree + Path.DirectorySeparatorChar,
            Key = "", Prefix = "archives", Multipart = true, PartMb = 8, UpThreads = 4,
        }, runtime, store);
        Assert.Equal("archives/tree_20261217_000000.tar.zst", plan.Key);
        Assert.Equal(plan.Key, plan.Request.Key);
        Assert.Equal(tree, plan.Request.Source);
        Assert.Same(store, plan.Request.Storage);
        Assert.Same(runtime, plan.Request.Runtime);
    }

    [Fact]
    public void BuildBackup_KeepsExplicitKey()
    {
        var plan = JobRequestBuilder.BuildBackup(new BackupFormInput { Source = "x", Key = "/custom/a.tar.zst" }, Runtime(), new FakeStore());
        Assert.Equal("custom/a.tar.zst", plan.Key);
    }

    [Fact]
    public void BuildRestore_RequiresKeyAndOutDir_AndForcesStripWithSubdir()
    {
        var runtime = Runtime();
        var store = new FakeStore();
        Assert.Throws<InvalidOperationException>(() => JobRequestBuilder.BuildRestore(new RestoreFormInput { Key = "", OutDir = "out" }, runtime, store));
        Assert.Throws<InvalidOperationException>(() => JobRequestBuilder.BuildRestore(new RestoreFormInput { Key = "x", OutDir = "" }, runtime, store));
        var plan = JobRequestBuilder.BuildRestore(new RestoreFormInput { Key = "/x.tar.zst", OutDir = "out", Subdir = true }, runtime, store);
        Assert.Equal("x.tar.zst", plan.Request.Key);
        Assert.True(plan.Request.Subdir);
        Assert.True(plan.Request.StripTop);
        Assert.Same(store, plan.Request.Storage);
    }

    [Fact]
    public void JobController_RejectsSecondJob_AndCancelPropagates()
    {
        using var c = new JobController();
        using var j = new Job();
        Assert.Same(j, c.Start(j));
        Assert.Same(j, c.Current);
        Assert.Throws<InvalidOperationException>(() => c.Start(new Job()));
        c.Cancel();
        Assert.True(j.Cancelled);
    }
}
