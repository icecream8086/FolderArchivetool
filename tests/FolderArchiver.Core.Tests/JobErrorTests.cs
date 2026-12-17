using FolderArchiver;
using Xunit;

namespace FolderArchiver.Tests;

/// 统一失败模型：类别 + 主消息 + 根因链；JobResult.Error 只是它的只读投影。
public class JobErrorTests
{
    [Fact]
    public void NestedCause_IsAppendedInOrder()
    {
        var root = new JobError(JobErrorKind.Storage, "pipe: NotFound (404)");
        var mid = new JobError(JobErrorKind.Pipe, "pipe: broken", root);
        var top = new JobError(JobErrorKind.ExtractTool, "解包失败：zstd=1 tar=0", mid);
        Assert.Equal("解包失败：zstd=1 tar=0；pipe: broken；pipe: NotFound (404)", top.Text);
    }

    [Fact]
    public void JobResult_Error_ProjectsFailureText()
    {
        var failure = new JobError(JobErrorKind.Storage, "对象不存在：x.tar.zst");
        var r = new JobResult { Ok = false, Failure = failure };
        Assert.Equal(failure.Text, r.Error);
        Assert.Same(failure, r.Failure);
    }

    [Fact]
    public void JobResult_WithoutFailure_HasEmptyError()
    {
        var r = new JobResult { Ok = true };
        Assert.Equal("", r.Error);
        Assert.Null(r.Failure);
    }

    [Fact]
    public void JobException_CarriesStructuredFailure()
    {
        var failure = new JobError(JobErrorKind.InvalidRequest, "请先填对象 key");
        var ex = new JobException(failure);
        Assert.Same(failure, ex.Failure);
        Assert.Equal(failure.Text, ex.Message);
    }
}
