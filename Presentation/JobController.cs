using System;
using System.Threading.Tasks;

namespace FolderArchiver;

/// 作业生命周期控制器：持有当前 Job、请求取消、等待完成、统一转换异常为 JobResult。
/// 不引用 WinForms；View 负责把回调结果画到控件上。
public sealed class JobController : IDisposable
{
    Job? current;
    public Job? Current => current;

    public Job Start(Job job)
    {
        if (current != null) throw new InvalidOperationException(I18n.T("status.running"));
        current = job;
        return job;
    }

    public async Task<JobResult> WaitAsync(Job job)
    {
        JobResult r;
        try { r = await job.Completion; }
        catch (Exception ex)
        {
            var failure = ex is JobException je ? je.Failure : new JobError(JobErrorKind.Internal, ex.Message);
            r = new JobResult { Ok = false, Failure = failure };
        }
        finally
        {
            if (ReferenceEquals(current, job)) current = null;
            job.Dispose();
        }
        return r;
    }

    public void Cancel() => current?.RequestCancel();
    public void Dispose() => Cancel();
}
