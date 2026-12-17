using System;
using System.Threading;
using System.Threading.Tasks;

namespace FolderArchiver;

/// 真实 OS 线程/Task 适配器：唯一调用 new Thread / Task.Run / Thread.Sleep 的引擎侧实现。
public sealed class ThreadJobExecutor : IJobExecutor
{
    public IJobWorker StartThread(Action work, string name, bool background = true)
    {
        var t = new Thread(() => work()) { IsBackground = background, Name = name };
        t.Start();
        return new Worker(t);
    }
    public Task Run(Action work) => Task.Run(work);
    public Task Run(Func<Task> work) => Task.Run(work);
    public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);

    sealed class Worker : IJobWorker
    {
        readonly Thread thread;
        public Worker(Thread thread) => this.thread = thread;
        public bool IsAlive => thread.IsAlive;
        public void Join(int millisecondsTimeout) => thread.Join(millisecondsTimeout);
        public void Dispose() { }
    }
}
