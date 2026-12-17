using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace FolderArchiver;

/// S3 分片上传（兼容 S3API 的后端：RustFS/MinIO/…）：
/// - 分片并行（线程数可调）
/// - 断点续传：UploadId + 已完成分片 ETag 存本地状态文件，进程重启后 ListParts 续传
/// - 只走标准 S3 API，关掉 AWS 特有校验头
public sealed class MultipartUploader : IDisposable
{
    readonly AmazonS3Client client;
    readonly S3Config cfg;

    public MultipartUploader(S3Config cfg)
    {
        this.cfg = cfg;
        client = new AmazonS3Client(new BasicAWSCredentials(cfg.AccessKey, cfg.SecretKey), cfg.AwsClientConfig());
    }

    /// 前缀规则与 OpenDAL 那边共用一份（S3Config.ObjectKey），这里不再自己拼
    public string ObjectKey(string key) => cfg.ObjectKey(key);

    sealed class State
    {
        public string Key { get; set; } = "";
        public string UploadId { get; set; } = "";
        public int PartMb { get; set; }
        public long Length { get; set; }
        public Dictionary<int, string> Parts { get; set; } = new();
    }

    static string StatePath(string file) => file + ".upstate";

    /// 返回本次真正上传的字节数与传统完成的分片总数
    public (long bytes, int parts) Upload(string file, string key, int partMb, int threads,
        Action<long, int>? progress, CancellationToken ct)
    {
        var len = new FileInfo(file).Length;
          // 分片计划与 OpenDAL 流式路径共用 S3PartSize.Plan：long 计算、5 MiB–5 GiB、片数 ≤ 10000
          var (partSize, total) = S3PartSize.Plan(len, partMb);
        if (total <= 0) total = 1;
        var objectKey = ObjectKey(key);
        var sp = StatePath(file);

        var state = new State { Key = objectKey, PartMb = partMb, Length = len };
        bool resumed = false;
        if (File.Exists(sp))
        {
            try
            {
                var prev = JsonSerializer.Deserialize<State>(File.ReadAllText(sp));
                if (prev != null && prev.Key == objectKey && prev.Length == len && prev.PartMb == partMb && !string.IsNullOrEmpty(prev.UploadId))
                {
                    state = prev;
                    resumed = true;
                }
            }
            catch { }
        }

        if (resumed)
        {
            try
            {
                var listed = client.ListPartsAsync(new ListPartsRequest
                {
                    BucketName = cfg.Bucket,
                    Key = objectKey,
                    UploadId = state.UploadId,
                }, ct).GetAwaiter().GetResult();
                if (listed.Parts != null)
                {
                    var onServer = listed.Parts.Where(p => p.PartNumber.HasValue)
                                               .ToDictionary(p => p.PartNumber!.Value, p => p.ETag);
                    // 以服务端为准，但保留本地已知（服务端可能还没刷出来）
                    foreach (var kv in onServer) state.Parts[kv.Key] = kv.Value;
                }
            }
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
            {
                // 分片会话已过期，重新开始
                state = new State { Key = objectKey, PartMb = partMb, Length = len };
                resumed = false;
            }
        }

        if (string.IsNullOrEmpty(state.UploadId))
        {
            var init = client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
            {
                BucketName = cfg.Bucket,
                Key = objectKey,
                ContentType = UploadMeta.ContentType(objectKey),
                Headers = { ContentDisposition = UploadMeta.ContentDisposition(objectKey) },
            }, ct).GetAwaiter().GetResult();
            state.UploadId = init.UploadId;
            Save(sp, state);
        }

        long sent = 0;
        int done = state.Parts.Count;
        int startDone = done;
        var gate = new System.Threading.Lock();

        void Save(string path, State s)
        {
            try { File.WriteAllText(path, JsonSerializer.Serialize(s)); } catch { }
        }

        var missing = Enumerable.Range(1, total).Where(n => !state.Parts.ContainsKey(n)).ToList();
        int degree = Math.Max(1, threads);

        Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = ct }, n =>
        {
            long pos = (long)(n - 1) * partSize;
            long size = Math.Min(partSize, len - pos);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    var resp = client.UploadPartAsync(new UploadPartRequest
                    {
                        BucketName = cfg.Bucket,
                        Key = objectKey,
                        UploadId = state.UploadId,
                        PartNumber = n,
                        FilePath = file,
                        FilePosition = pos,
                        PartSize = size,
                        IsLastPart = n == total,
                    }, ct).GetAwaiter().GetResult();

                    lock (gate)
                    {
                        state.Parts[n] = resp.ETag;
                        sent += size;
                        done++;
                        progress?.Invoke(sent, done);
                        Save(sp, state);
                    }
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) when (attempt < 3)
                {
                    Thread.Sleep(500 * attempt);
                }
            }
        });

        var parts = Enumerable.Range(1, total)
            .Select(n => new Amazon.S3.Model.PartETag { PartNumber = n, ETag = state.Parts.TryGetValue(n, out var t) ? t : null })
            .ToList();
        if (parts.Any(p => p.ETag == null)) throw new IOException("有分片未完成：" + string.Join(",", parts.Where(p => p.ETag == null).Select(p => p.PartNumber)));

        client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
        {
            BucketName = cfg.Bucket,
            Key = objectKey,
            UploadId = state.UploadId,
            PartETags = parts,
        }, ct).GetAwaiter().GetResult();

        try { File.Delete(sp); } catch { }
        return (len, total);
    }

    public void Dispose()
    {
        try { client?.Dispose(); } catch { }
    }
}