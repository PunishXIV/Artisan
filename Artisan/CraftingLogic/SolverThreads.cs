using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Artisan.CraftingLogic;

// Low-priority threads for solving, so planning never competes with the game's own threads for a core
internal sealed class SolverThreads : TaskScheduler
{
    /// <summary>For the craft in progress only, so estimates can't hold up the next action.</summary>
    public static readonly SolverThreads Live = new("Artisan solver", 1);

    public static readonly SolverThreads Background = new("Artisan background solver", Math.Clamp(Environment.ProcessorCount / 4, 2, 4));

    private readonly BlockingCollection<Task> _queue = new();
    private readonly Lazy<bool> _started;
    private volatile bool _stopping;

    private SolverThreads(string name, int threads)
    {
        _started = new(() =>
        {
            for (var i = 0; i < threads; i++)
                new Thread(Work) { Name = name, IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
            return true;
        });
    }

    public static Task<T> Run<T>(Func<T> work)
        => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.DenyChildAttach, Background);

    public static void Stop()
    {
        foreach (var threads in new[] { Live, Background })
        {
            threads._stopping = true;
            threads._queue.CompleteAdding();
        }
    }

    private void Work()
    {
        foreach (var task in _queue.GetConsumingEnumerable())
            if (!_stopping)
                TryExecuteTask(task);
    }

    protected override void QueueTask(Task task)
    {
        if (_stopping)
            return;
        _ = _started.Value;
        try
        {
            _queue.Add(task);
        }
        catch (InvalidOperationException)
        {
            // stopped in the meantime
        }
    }

    // Parallel.For waits for helpers that never got a thread by running them here
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => TryExecuteTask(task);

    protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();
}
