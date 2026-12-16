using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace FolderArchiver;

/// 对象头（Content-Type / Content-Disposition / 长度）
public sealed record ObjectHead(string ContentType, string ContentDisposition, long Length);

/// 一次写入会话：Flush/Complete 才真正落对象；失败或中途 Dispose 必须 Abort，避免留下未完成分片。
public interface IUploadSink : IDisposable
{
    void Write(byte[] buffer, int offset, int count);
    void Flush();
    void Complete();
    void Abort();
}

/// 对象存储端口：业务只依赖它，不依赖 OpenDAL / AWSSDK / S3Config 的驱动细节。
public interface IObjectStore : IDisposable
{
    /// 展示前缀："s3://<bucket>/"
    string LocationPrefix { get; }
    /// 未显式给分片大小时使用的配置值（MiB）
    int DefaultPartMb { get; }
    /// 把用户输入（含粘贴的公开链接 / s3:// 链接）收敛成强类型逻辑 key
    ObjectKey ResolveKey(string input);
    /// 逻辑 key → 带 prefix 的真实对象 key（展示/诊断用）
    string FullKey(ObjectKey key);
    (Stream stream, long Length) OpenRead(ObjectKey key);
    IUploadSink OpenWrite(ObjectKey key, int partMb = 0, int bufferSize = 8 << 20);
    /// 本地文件断点续传分片上传（AWSSDK 路径）；返回上传字节数与分片数
    (long Bytes, int Parts) UploadMultipart(string localPath, ObjectKey key, int partMb, int threads, Action<long, int>? progress, CancellationToken ct);
    bool Exists(ObjectKey key);
    void Delete(ObjectKey key);
    List<ObjectKey> VolumeKeys(ObjectKey key, int max = 100000);
    ObjectHead Head(ObjectKey key);
    void SetMeta(ObjectKey key);
}
