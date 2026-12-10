using System.Collections.Concurrent;

namespace BackupZCrypt.TestUtilities.Threading;

/// <summary>
/// A synchronization context that queues every post until the test drains the queue, so code that
/// marshals work back to a UI thread can be stepped through deterministically.
/// </summary>
public sealed class ManualSynchronizationContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();

    /// <summary>
    /// Gets how many posted callbacks are waiting.
    /// </summary>
    public int PendingCount => this.queue.Count;

    /// <inheritdoc />
    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        this.queue.Enqueue((d, state));
    }

    /// <inheritdoc />
    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        d(state);
    }

    /// <inheritdoc />
    public override SynchronizationContext CreateCopy()
    {
        return this;
    }

    /// <summary>
    /// Runs the waiting callbacks, including any they post in turn, on the calling thread.
    /// </summary>
    /// <returns>How many callbacks ran.</returns>
    public int RunPending()
    {
        var count = 0;

        while (this.queue.TryDequeue(out var item))
        {
            item.Callback(item.State);
            count++;
        }

        return count;
    }
}
