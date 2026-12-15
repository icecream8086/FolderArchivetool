using System;
using System.Collections.Generic;
using System.IO;
using Amazon.S3;
using Amazon.S3.Model;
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
        // 元数据必须在这里给：不设 Content-Type 的对象会被浏览器当文本打开
        var wo = partMb > 0
            ? new WriteOptions
            {
                ContentType = UploadMeta.ContentType(key),
                ContentDisposition = UploadMeta.ContentDisposition(key),
                Chunk = S3PartSize.Bytes(partMb),
            }
            : new WriteOptions
            {
                ContentType = UploadMeta.ContentType(key),
                ContentDisposition = UploadMeta.ContentDisposition(key),
            };
        return op.OpenWriteStream(Config.ObjectKey(key), wo, bufferSize);
    }

    /// 读对象元数据（诊断用：确认 Content-Type / Content-Disposition 是否真的写进去了）
    public (string ContentType, string ContentDisposition, long Length) Head(string key)
    {
        var cfg = Config;
        using var client = new AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(cfg.AccessKey, cfg.SecretKey), cfg.AwsClientConfig());
        var m = client.GetObjectMetadataAsync(new GetObjectMetadataRequest
        {
            BucketName = cfg.Bucket,
            Key = cfg.ObjectKey(key),
        }).GetAwaiter().GetResult();
        return (m.Headers.ContentType ?? "", m.Headers.ContentDisposition ?? "", m.ContentLength);
    }

    /// 修补已有对象的元数据（服务端 CopyObject + REPLACE，不重传数据）。
    /// 用途：本修复之前上传的对象没有 Content-Type，公开链接会被浏览器当文本打开。
    public void SetMeta(string key)
    {
        var cfg = Config;
        var k = cfg.ObjectKey(key);
        using var client = new AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(cfg.AccessKey, cfg.SecretKey), cfg.AwsClientConfig());
        var req = new CopyObjectRequest
        {
            SourceBucket = cfg.Bucket,
            SourceKey = k,
            DestinationBucket = cfg.Bucket,
            DestinationKey = k,
            MetadataDirective = S3MetadataDirective.REPLACE,
            ContentType = UploadMeta.ContentType(key),
        };
        req.Headers.ContentDisposition = UploadMeta.ContentDisposition(key);
        client.CopyObjectAsync(req).GetAwaiter().GetResult();
    }

    public (Stream stream, long length) OpenRead(string key)
    {
        var k = Config.ObjectKey(key);
        long len;
        try { len = (long)op.Stat(k, new StatOptions()).ContentLength; }
        catch (Exception ex) when (IsNotFound(ex))
        {
            throw new InvalidOperationException(I18n.T("e.objectNotFound", Config.ResolveKey(key)), ex);
        }
        return (op.OpenReadStream(k, new ReadOptions()), len);
    }

    static bool IsNotFound(Exception ex)
    {
        var m = ex.Message ?? "";
        return m.Contains("NotFound", StringComparison.OrdinalIgnoreCase)
            || m.Contains("NoSuchKey", StringComparison.OrdinalIgnoreCase)
            || m.Contains("status: 404", StringComparison.OrdinalIgnoreCase);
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
