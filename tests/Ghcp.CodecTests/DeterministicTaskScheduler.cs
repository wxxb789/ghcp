using System.Collections.Concurrent;

namespace Ghcp.CodecTests;

internal sealed class DeterministicTaskScheduler : TaskScheduler
{
    private readonly ConcurrentQueue<Action> _ready = new();
    private readonly int _pumpThreadId = Environment.CurrentManagedThreadId;
    private readonly SynchronizationContext _context;
    private int _wrongThreadId;

    public DeterministicTaskScheduler() => _context = new PumpContext(this);

    public void AssertPumpThread()
    {
        int thread = Environment.CurrentManagedThreadId;
        if (thread != _pumpThreadId)
        {
            Interlocked.CompareExchange(ref _wrongThreadId, thread, 0);
            throw WrongThread(thread);
        }

        int wrong = Volatile.Read(ref _wrongThreadId);
        if (wrong != 0)
        {
            throw WrongThread(wrong);
        }
    }

    private InvalidOperationException WrongThread(int thread) =>
        new($"Expected pump thread {_pumpThreadId}, but work ran on thread {thread}.");

    public Task Start(Func<Task> action) =>
        Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.DenyChildAttach, this).Unwrap();

    public Task DeferTransportAsync(int turns)
    {
        AssertPumpThread();
        var ready = new TaskCompletionSource();
        _ready.Enqueue(Resume);
        return ready.Task;

        void Resume()
        {
            if (--turns == 0)
            {
                CompleteTransport(ready.SetResult);
            }
            else
            {
                _ready.Enqueue(Resume);
            }
        }
    }

    public static void CompleteTransport(Action complete)
    {
        // HttpClient/HttpContent do not capture the pump. Inline their internal
        // continuations, then let the dispatcher post back to its own context.
        SynchronizationContext? prior = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            complete();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    public void Run(Action action)
    {
        AssertPumpThread();
        SynchronizationContext? prior = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_context);
        try
        {
            action();
            Pump();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    public void Pump()
    {
        AssertPumpThread();
        while (_ready.TryDequeue(out Action? action))
        {
            action();
        }
        AssertPumpThread();
    }

    protected override void QueueTask(Task task) => _ready.Enqueue(() => TryExecuteTask(task));
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
    protected override IEnumerable<Task>? GetScheduledTasks() => null;

    private sealed class PumpContext(DeterministicTaskScheduler scheduler) : SynchronizationContext
    {
        public override SynchronizationContext CreateCopy() => this;
        public override void Post(SendOrPostCallback callback, object? state) => scheduler._ready.Enqueue(() => callback(state));
        public override void Send(SendOrPostCallback callback, object? state)
        {
            scheduler.AssertPumpThread();
            callback(state);
        }
    }
}
