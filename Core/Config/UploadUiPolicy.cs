namespace FolderArchiver;

/// 备份页的“可用性规则”抽成纯函数：以前散在 ApplyUiRules 里，
/// 既没法单测、也没法用 Z3 证明互斥性。现在 UI 只负责把状态喂进来、把结果贴到控件上。
public readonly record struct UploadUiState(bool Multipart, int VolumeMb, int PackIndex);

public static class UploadUiPolicy
{
    public const int PackSingle = 0;
    public const int PackAuto = 1;
    public const int PackFair = 2;

    /// 规则：流式模式必须收回分卷与并行打包（两者都要先落盘）；分片模式原样保留用户选择。
    public static UploadUiState Normalize(bool multipart, int volumeMb, int packIndex)
    {
        if (volumeMb < 0) volumeMb = 0;
        packIndex = packIndex < PackSingle ? PackSingle : packIndex > PackFair ? PackFair : packIndex;
        return multipart
            ? new UploadUiState(true, volumeMb, packIndex)
            : new UploadUiState(false, 0, PackSingle);
    }

    /// 四个控件的可用性同源：全部等于「分片模式」。
    public static bool PartEnabled(in UploadUiState s) => s.Multipart;
    public static bool ThreadsEnabled(in UploadUiState s) => s.Multipart;
    public static bool VolumeEnabled(in UploadUiState s) => s.Multipart;
    public static bool PackEnabled(in UploadUiState s) => s.Multipart;
}
