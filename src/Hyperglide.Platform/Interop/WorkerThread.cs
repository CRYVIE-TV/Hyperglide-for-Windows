using System.Collections.Concurrent;
namespace Hyperglide.Platform;

/// <summary>One background MTA thread that runs jobs in order. It keeps thread-bound COM and imaging objects off the thread pool.</summary>
internal sealed class WorkerThread : IDisposable
{
    private readonly BlockingCollection<Action> jobs = [];
    private readonly Thread thread;

    public WorkerThread(string name, ThreadPriority priority = ThreadPriority.Normal)
    {
        thread = new(() => { foreach (var job in jobs.GetConsumingEnumerable()) job(); }) { IsBackground = true, Name = name, Priority = priority };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public bool IsCurrent => Thread.CurrentThread == thread;

    public Task<T> Run<T>(Func<T> job)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Execute()
        {
            try { done.SetResult(job()); }
            catch (Exception e) { done.SetException(e); }
        }
        if (IsCurrent) Execute();
        else
            try { jobs.Add(Execute); }
            catch (InvalidOperationException) { done.SetCanceled(); }
        return done.Task;
    }
    public Task Run(Action job) => Run(() => { job(); return true; });

    public void Dispose() => jobs.CompleteAdding();
}
