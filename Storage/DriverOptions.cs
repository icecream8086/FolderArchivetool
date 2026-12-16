using System;
using System.Collections.Generic;
using Amazon.Runtime;
using Amazon.S3;

namespace FolderArchiver;

/// S3 适配器的连接参数（只在驱动层出现；Core 不再引用 OpenDAL / AWSSDK）
public static class S3DriverOptions
{
    /// OpenDAL 的连接选项（唯一一份：endpoint/region/凭据/path-style）
    public static Dictionary<string, string> OpenDalOptions(this S3Config cfg)
    {
        var o = new Dictionary<string, string>
        {
            ["endpoint"] = cfg.Endpoint,
            ["region"] = cfg.Region,
            ["bucket"] = cfg.Bucket,
            ["access_key_id"] = cfg.AccessKey,
            ["secret_access_key"] = cfg.SecretKey,
            ["enable_virtual_host_style"] = "false",
            ["disable_config_load"] = "true",
            ["disable_ec2_metadata"] = "true",
        };
        if (!string.IsNullOrEmpty(cfg.SessionToken)) o["session_token"] = cfg.SessionToken;
        return o;
    }

    /// AWSSDK 的连接参数（唯一一份）：path-style + 关掉 AWS 特有校验头（RustFS/MinIO 不认）
    public static AmazonS3Config AwsClientConfig(this S3Config cfg)
    {
        return new AmazonS3Config
        {
            ServiceURL = cfg.Endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = cfg.Region,
            UseHttp = cfg.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase),
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            Timeout = TimeSpan.FromMinutes(30),
        };
    }
}
