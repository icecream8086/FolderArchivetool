using System;
using System.Collections.Generic;
using System.IO;
using OpenDAL;
using OpenDAL.Options;

namespace FolderArchiver;

/// OpenDAL 封装：统一 s3 / fs / webdav 等后端，签名、分片、重试都交给它
public sealed class Storage : IDisposable
{
    readonly Operator op;
    public S3Config Config { get; }

    public Storage(S3Config cfg, string scheme = "s3")
    {
        Config = cfg;
        // 连接选项与 key 规则都在 S3Config 里（两种 SDK 共用一份语义）
        op = new Operator(scheme, cfg.OpenDalOptions());
    }

    // 返回具体类型：调用方要能显式 Complete()/Abort()，不能只靠 Dispose
    // partMb > 0 时交给 OpenDAL 的 multipart 分片大小（Chunk），否则用后端默认
    public OpenDAL.OperatorOutputStream OpenWrite(string key, int partMb = 0, int bufferSize = 8 << 20)
    {
        var wo = partMb > 0
            ? new WriteOptions { Chunk = S3PartSize.Bytes(partMb) }
            : new WriteOptions();
        return op.OpenWriteStream(Config.ObjectKey(key), wo, bufferSize);
    }

    public (Stream stream, long length) OpenRead(string key)
    {
        var k = Config.ObjectKey(key);
        long len = 0;
        try { len = (long)op.Stat(k, new StatOptions()).ContentLength; } catch { }
        return (op.OpenReadStream(k, new ReadOptions()), len);
    }

    public bool Exists(string key)
    {
        try { return op.Exists(Config.ObjectKey(key)); } catch { return false; }
    }

    public void Delete(string key) => op.Delete(Config.ObjectKey(key), new DeleteOptions());

    /// 分卷探测：key 本身不存在时，看 key.001/.002/… 是否存在（HEAD 很便宜，不列举）
    public List<string> VolumeKeys(string key, int max = 100000)
    {
        var list = new List<string>();
        if (!Exists(key + ".001")) return list;
        for (int i = 1; i <= max; i++)
        {
            var k = key + "." + i.ToString("000");
            if (!Exists(k)) break;
            list.Add(k);
        }
        return list;
    }

    public void Dispose()
    {
        try { op?.Dispose(); } catch { }
    }
}