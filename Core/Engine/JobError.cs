using System;

namespace FolderArchiver;

/// 作业失败的稳定类别：别再用“最后一行的自由文本”当错误模型。
public enum JobErrorKind
{
    Unknown,
    Cancelled,
    Internal,
    InvalidRequest,
    ArchiveTool,
    ExtractTool,
    Segments,
    Upload,
    Storage,
    InputIo,
    OutputIo,
    Pipe,
    Warning,
    Rename,
    NoVolumes,
    BadPath,
}

/// 结构化失败：类别 + 已本地化主消息 + 可选根因链。Text 是给日志/UI 的统一文本。
public sealed record JobError(JobErrorKind Kind, string Message, JobError? Cause = null)
{
    public string Text => Cause is { Message.Length: > 0 } c ? Message + "；" + c.Text : Message;
    public override string ToString() => Text;
}

/// 同步校验/启动阶段失败也走同一错误模型；Message 保持与原来一致的面向用户文案。
public sealed class JobException : Exception
{
    public JobError Failure { get; }
    public JobException(JobError failure, Exception? inner = null) : base(failure.Text, inner) => Failure = failure;
}
