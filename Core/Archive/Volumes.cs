using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FolderArchiver;

/// 边写边切卷：name.tar.zst.001 / .002 / …
/// 卷切在 zstd 输出流的任意字节位置都没问题——恢复时按序拼接就是一个完整 zstd 流，
/// 所以不需要 split/7z 那种“卷内独立压缩”，tar+zstd 的语义完全不变。
public sealed class VolumeWriter : Stream
{
    readonly IFileSystem fileSystem;
    readonly string basePath;
    readonly long volSize;
    readonly List<string> files = new();
    Stream? fs;
    long inCurrent;
    int index;

    public VolumeWriter(IFileSystem fileSystem, string basePath, long volumeSize)
    {
        this.fileSystem = fileSystem;
        this.basePath = basePath;
        volSize = Math.Max(1, volumeSize);
    }

    public IReadOnlyList<string> Files => files;

    void Roll()
    {
        fs?.Dispose();
        index++;
        var p = $"{basePath}.{index:000}";
        fs = fileSystem.Open(p, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        files.Add(p);
        inCurrent = 0;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        while (count > 0)
        {
            if (fs == null || inCurrent >= volSize) Roll();
            if (fs == null) throw new InvalidOperationException(I18n.T("e.badPath"));
            int take = (int)Math.Min(count, volSize - inCurrent);
            fs.Write(buffer, offset, take);
            offset += take;
            count -= take;
            inCurrent += take;
        }
    }

    public override void Flush() { fs?.Flush(); }

    public override void Close()
    {
        fs?.Flush();
        fs?.Dispose();
        fs = null;
        base.Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { fs?.Dispose(); fs = null; }
        base.Dispose(disposing);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => files.Sum(f => fileSystem.FileLength(f));
    public override long Position { get => Length; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// 按序拼接多个数据源：本地卷、S3 卷都用它（一次只开一个流）
public sealed class ConcatStream : Stream
{
    readonly IReadOnlyList<Func<Stream>> openers;
    int idx;
    Stream? cur;
    long read;

    public ConcatStream(IReadOnlyList<Func<Stream>> openers) => this.openers = openers;
    public ConcatStream(IFileSystem fs, IEnumerable<string> files) => openers = files.Select(f => (Func<Stream>)(() => fs.OpenRead(f))).ToList();

    public override int Read(byte[] buffer, int offset, int count)
    {
        while (true)
        {
            if (cur == null)
            {
                if (idx >= openers.Count) return 0;
                cur = openers[idx]();
            }
            int n = cur.Read(buffer, offset, count);
            if (n > 0) { read += n; return n; }
            cur.Dispose();
            cur = null;
            idx++;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => read; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { try { cur?.Dispose(); } catch { } cur = null; }
        base.Dispose(disposing);
    }
}

public static class Volumes
{
    // 3 位起步：卷号过 999 会变成 .1000，仍然要认（1 MiB 分卷时 1 GiB 就有 1024 卷）
    static readonly Regex VolRx = new(@"\.(\d{3,})$", RegexOptions.Compiled);

    /// 卷号（解析失败给最大值，排到最后）
    public static int VolIndexOf(string path)
    {
        var m = VolRx.Match(Path.GetFileName(path));
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : int.MaxValue;
    }

    public static bool LooksLikeVolume(string path) => VolRx.IsMatch(path);

    public static string VolRxRemove(string name) => VolRx.Replace(name, "");

    /// 用户可能填基础归档名 x.tar.zst 而不是具体卷 x.tar.zst.001；基础文件不存在但 .001 存在时自动落到 .001。
    public static string ResolveEntry(IFileSystem fs, string archivePath)
        => !fs.FileExists(archivePath) && fs.FileExists(archivePath + ".001") ? archivePath + ".001" : archivePath;

    /// 检查卷链是否从 .001 开始连续；返回缺失的卷号（最多列 20 个，防异常大编号拖垮）
    public static List<int> Missing(IReadOnlyList<string> files)
    {
        var present = new HashSet<int>();
        foreach (var f in files) { var n = VolIndexOf(f); if (n != int.MaxValue) present.Add(n); }
        var missing = new List<int>();
        if (present.Count == 0) return missing;
        int expected = 1;
        foreach (var n in present.OrderBy(x => x))
        {
            while (expected < n && missing.Count < 20) missing.Add(expected++);
            if (n >= expected) expected = n + 1;
            if (missing.Count >= 20) break;
        }
        return missing;
    }

    /// 传入任意一个卷（或 .001），返回按序排列的整组卷
    public static List<string> Resolve(IFileSystem fs, string anyPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(anyPath))!;
        var baseName = VolRx.Replace(Path.GetFileName(anyPath), "");
        var list = fs.EnumerateFiles(dir, baseName + ".*")
            .Where(f => VolRx.IsMatch(f))
            .OrderBy(VolIndexOf)          // 数字序：.999 < .1000（字符串序会反过来）
            .ToList();
        return list.Count > 0 ? list : new List<string> { anyPath };
    }
}
