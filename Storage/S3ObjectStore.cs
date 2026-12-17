using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using OpenDAL;
using OpenDAL.Options;

namespace FolderArchiver;

/// S3 对象存储适配器：OpenDAL 流式读写 + AWSSDK 元数据/分片上传。
/// 业务只看到 IObjectStore 端口；OpenDAL/AWSSDK 的类型不出这个工程。
public sealed class S3ObjectStore : IObjectStore
{
    readonly OpenDAL.Operator op;
    public S3Config Config { get; }

    public S3ObjectStore(S3Config cfg, string scheme = "s3")
    {
        Config = cfg;
        op = new OpenDAL.Operator(scheme, cfg.OpenDalOptions());
    }

    public string LocationPrefix => "s3://" + Config.Bucket + "/";
    public int DefaultPartMb => Config.PartSizeMb;
    public ObjectKey ResolveKey(string input) => ObjectKey.Parse(Config.ResolveKey(input));
    public string FullKey(ObjectKey key) => Config.ObjectKey(key.Value);

    /// 元数据必须在这里给：不设 Content-Type 的对象会被浏览器当文本打开
    public IUploadSink OpenWrite(ObjectKey key, int partMb = 0, int bufferSize = 8 << 20)
    {
        var wo = partMb > 0
            ? new WriteOptions
            {
                ContentType = UploadMeta.ContentType(key.Value),
                ContentDisposition = UploadMeta.ContentDisposition(key.Value),
                Chunk = S3PartSize.Bytes(partMb),
            }
            : new WriteOptions
            {
                ContentType = UploadMeta.ContentType(key.Value),
                ContentDisposition = UploadMeta.ContentDisposition(key.Value),
            };
        return new OpenDalUploadSink(op.OpenWriteStream(Config.ObjectKey(key.Value), wo, bufferSize));
    }

    /// 读对象元数据（诊断用：确认 Content-Type / Content-Disposition 是否真的写进去了）
    public ObjectHead Head(ObjectKey key)
    {
        var cfg = Config;
        using var client = new AmazonS3Client(new BasicAWSCredentials(cfg.AccessKey, cfg.SecretKey), cfg.AwsClientConfig());
        var m = client.GetObjectMetadataAsync(new GetObjectMetadataRequest
        {
            BucketName = cfg.Bucket,
            Key = Config.ObjectKey(key.Value),
        }).GetAwaiter().GetResult();
        return new ObjectHead(m.Headers.ContentType ?? "", m.Headers.ContentDisposition ?? "", m.ContentLength);
    }

    /// 修补已有对象的元数据（服务端 CopyObject + REPLACE，不重传数据）。
    /// 用途：本修复之前上传的对象没有 Content-Type，公开链接会被浏览器当文本打开。
    public void SetMeta(ObjectKey key)
    {
        var cfg = Config;
        var k = Config.ObjectKey(key.Value);
        using var client = new AmazonS3Client(new BasicAWSCredentials(cfg.AccessKey, cfg.SecretKey), cfg.AwsClientConfig());
        var req = new CopyObjectRequest
        {
            SourceBucket = cfg.Bucket,
            SourceKey = k,
            DestinationBucket = cfg.Bucket,
            DestinationKey = k,
            MetadataDirective = S3MetadataDirective.REPLACE,
            ContentType = UploadMeta.ContentType(key.Value),
        };
        req.Headers.ContentDisposition = UploadMeta.ContentDisposition(key.Value);
        client.CopyObjectAsync(req).GetAwaiter().GetResult();
    }

    public (Stream stream, long Length) OpenRead(ObjectKey key)
    {
        var k = Config.ObjectKey(key.Value);
        long len;
        try { len = (long)op.Stat(k, new StatOptions()).ContentLength; }
        catch (Exception ex) when (IsNotFound(ex))
        {
            throw new JobException(new JobError(JobErrorKind.Storage, I18n.T("e.objectNotFound", key.Value)), ex);
        }
        catch (Exception ex)
        {
            throw new JobException(new JobError(JobErrorKind.Storage, ex.Message), ex);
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

    public bool Exists(ObjectKey key)
    {
        try { return op.Exists(Config.ObjectKey(key.Value)); }
        catch (Exception ex) when (IsNotFound(ex)) { return false; }
        catch (Exception ex) { throw new JobException(new JobError(JobErrorKind.Storage, ex.Message), ex); }
    }

    public void Delete(ObjectKey key) => op.Delete(Config.ObjectKey(key.Value), new DeleteOptions());

    /// 分卷探测：key 本身不存在，就按 key.001/.002/… 探测（HEAD 便宜，不列举）
    public List<ObjectKey> VolumeKeys(ObjectKey key, int max = 100000)
    {
        if (!Exists(key.Append(".001"))) return new List<ObjectKey>();
        var prefix = Config.ObjectKey(key.Value) + ".";
        try
        {
            var cfg = Config;
            using var client = new AmazonS3Client(new BasicAWSCredentials(cfg.AccessKey, cfg.SecretKey), cfg.AwsClientConfig());
            var found = new List<(int Num, string Tail)>();
            string? token = null;
            do
            {
                var resp = client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = cfg.Bucket, Prefix = prefix, ContinuationToken = token }).GetAwaiter().GetResult();
                foreach (var o in resp.S3Objects ?? new List<S3Object>())
                {
                    var tail = o.Key.StartsWith(prefix, StringComparison.Ordinal) ? o.Key[prefix.Length..] : "";
                    if (tail.Length >= 3 && tail.Length <= 9 && tail.All(char.IsDigit) && int.TryParse(tail, out var n)) found.Add((n, tail));
                }
                token = resp.IsTruncated == true ? resp.NextContinuationToken : null;
            } while (!string.IsNullOrEmpty(token) && found.Count < max);
            if (found.Count == 0) return new List<ObjectKey>();
            found.Sort((a, b) => a.Num.CompareTo(b.Num));
            var list = new List<ObjectKey>();
            foreach (var (_, tail) in found) { if (list.Count >= max) break; list.Add(key.Append("." + tail)); }
            return list;
        }
        catch
        {
            // 无列举权限时退回旧的 HEAD 连续探测
            var list = new List<ObjectKey>();
            for (int i = 1; i <= max; i++)
            {
                var k = key.Append("." + i.ToString("000"));
                if (!Exists(k)) break;
                list.Add(k);
            }
            return list;
        }
    }

    public (long Bytes, int Parts) UploadMultipart(string localPath, ObjectKey key, int partMb, int threads,
        Action<long, int>? progress, CancellationToken ct)
    {
        using var up = new MultipartUploader(Config);
        return up.Upload(localPath, key.Value, partMb, threads, progress, ct);
    }

    public void Dispose()
    {
        try { op?.Dispose(); } catch { }
    }

    /// OpenDAL 写流包装：Complete 后 Dispose 不能 Abort；未完成就 Dispose 一律 Abort。
    sealed class OpenDalUploadSink : IUploadSink
    {
        readonly OpenDAL.OperatorOutputStream inner;
        bool finished;

        public OpenDalUploadSink(OpenDAL.OperatorOutputStream inner) => this.inner = inner;
        public void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public void Flush() => inner.Flush();
        public void Complete() { inner.Complete(); finished = true; }
        public void Abort()
        {
            if (finished) return;
            finished = true;
            try { inner.Abort(); } catch { }
        }
        public void Dispose()
        {
            if (!finished) { finished = true; try { inner.Abort(); } catch { } }
            try { inner.Dispose(); } catch { }
        }
    }
}