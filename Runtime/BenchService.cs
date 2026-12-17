namespace FolderArchiver;

/// IBenchmark 端口到 Runtime 静态 Bench 的适配器。
public sealed class BenchService : IBenchmark
{
    public BenchData LoadFor(string srcDir) => Bench.LoadFor(srcDir);
    public void Learn(int files, long bytes, double seconds, int shards, int level, string? srcDir = null)
        => Bench.Learn(files, bytes, seconds, shards, level, srcDir);
}
