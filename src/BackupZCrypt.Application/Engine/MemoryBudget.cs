namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Bounds the memory the work in flight of a run holds, counted both in bytes and in items, and lets
/// a caller wait until there is room for more.
/// </summary>
/// <remarks>
/// <para>
/// Counting bytes rather than items lets many small chunks or files be processed at once while still
/// bounding memory when the items are large: a budget for four four-megabyte buffers admits four
/// large items or dozens of small ones. The item count still caps how many run at once, so small
/// items cannot crowd the thread pool.
/// </para>
/// <para>
/// Waiters are served strictly in arrival order, so a large request is never starved by a stream of
/// small ones overtaking it, and a request larger than the whole budget is weighed as the whole
/// budget, so it still runs once nothing else holds any of it. Every acquisition must be matched by
/// exactly one <see cref="Release"/> of the same number of bytes.
/// </para>
/// </remarks>
internal sealed class MemoryBudget
{
    /// <summary>
    /// Guards the available amounts and the queue of waiters.
    /// </summary>
    private readonly Lock gate = new();

    /// <summary>
    /// The callers waiting for room, in arrival order.
    /// </summary>
    private readonly LinkedList<Waiter> waiters = [];

    /// <summary>
    /// The number of bytes not held by any caller.
    /// </summary>
    private long availableBytes;

    /// <summary>
    /// The number of items that may still start.
    /// </summary>
    private int availableItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryBudget"/> class.
    /// </summary>
    /// <param name="capacity">The number of bytes the work in flight may hold at once.</param>
    /// <param name="items">The number of items that may be in flight at once.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> or <paramref name="items"/> is not positive.</exception>
    internal MemoryBudget(long capacity, int items)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(items);

        this.Capacity = capacity;
        this.Items = items;
        this.availableBytes = capacity;
        this.availableItems = items;
    }

    /// <summary>
    /// Gets the number of bytes the work in flight may hold at once.
    /// </summary>
    internal long Capacity { get; }

    /// <summary>
    /// Gets the number of items that may be in flight at once.
    /// </summary>
    internal int Items { get; }

    /// <summary>
    /// Gets the number of bytes no caller holds.
    /// </summary>
    internal long AvailableBytes
    {
        get
        {
            lock (this.gate)
            {
                return this.availableBytes;
            }
        }
    }

    /// <summary>
    /// Gets the number of items that may still start.
    /// </summary>
    internal int AvailableItems
    {
        get
        {
            lock (this.gate)
            {
                return this.availableItems;
            }
        }
    }

    /// <summary>
    /// Takes room for an item of the given size if it is free now and nobody is waiting ahead.
    /// </summary>
    /// <param name="bytes">The number of bytes the item holds.</param>
    /// <returns><see langword="true"/> when the room was taken and must later be released.</returns>
    internal bool TryAcquire(long bytes)
    {
        var amount = this.Weigh(bytes);

        lock (this.gate)
        {
            if (this.waiters.Count is not 0 || !this.Fits(amount))
            {
                return false;
            }

            this.Take(amount);
            return true;
        }
    }

    /// <summary>
    /// Takes room for an item of the given size, waiting behind every earlier caller until there is
    /// enough.
    /// </summary>
    /// <param name="bytes">The number of bytes the item holds.</param>
    /// <param name="cancellationToken">A token to stop waiting; no room is held once it is honored.</param>
    /// <returns>A task that completes once the room has been taken; it must later be released.</returns>
    /// <exception cref="OperationCanceledException">The wait was cancelled before room was taken.</exception>
    internal async Task AcquireAsync(long bytes, CancellationToken cancellationToken)
    {
        var amount = this.Weigh(bytes);
        Waiter waiter;

        lock (this.gate)
        {
            if (this.waiters.Count is 0 && this.Fits(amount))
            {
                this.Take(amount);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            waiter = new Waiter(amount);
            waiter.Node = this.waiters.AddLast(waiter);
        }

        await using (
            cancellationToken.Register(
                static state =>
                {
                    var (budget, pending, token) = ((MemoryBudget, Waiter, CancellationToken))state!;
                    budget.Cancel(pending, token);
                },
                (this, waiter, cancellationToken)
            )
        )
        {
            await waiter.Completion.Task.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Gives back room an item of the given size held, and lets the waiters it makes room for start.
    /// </summary>
    /// <param name="bytes">The number of bytes the item was acquired with.</param>
    /// <exception cref="InvalidOperationException">More room was released than was taken.</exception>
    internal void Release(long bytes)
    {
        var amount = this.Weigh(bytes);
        List<Waiter>? granted = null;

        lock (this.gate)
        {
            if (this.availableItems >= this.Items || this.availableBytes + amount > this.Capacity)
            {
                throw new InvalidOperationException("More room was released than was taken.");
            }

            this.availableBytes += amount;
            this.availableItems++;
            this.GrantWaiters(ref granted);
        }

        Complete(granted);
    }

    /// <summary>
    /// Completes the waits of the callers that were just given room.
    /// </summary>
    /// <param name="granted">The callers given room, or <see langword="null"/> when there are none.</param>
    private static void Complete(List<Waiter>? granted)
    {
        foreach (var waiter in granted ?? [])
        {
            _ = waiter.Completion.TrySetResult();
        }
    }

    /// <summary>
    /// Returns the number of bytes a request of the given size takes from the budget: never less than
    /// nothing and never more than the whole budget.
    /// </summary>
    /// <param name="bytes">The number of bytes requested.</param>
    /// <returns>The number of bytes taken.</returns>
    private long Weigh(long bytes)
    {
        return Math.Clamp(bytes, 0, this.Capacity);
    }

    /// <summary>
    /// Determines whether an item of the given weight fits in the room left. Call it holding the gate.
    /// </summary>
    /// <param name="amount">The weighed number of bytes.</param>
    /// <returns><see langword="true"/> when the item fits.</returns>
    private bool Fits(long amount)
    {
        return this.availableItems > 0 && this.availableBytes >= amount;
    }

    /// <summary>
    /// Takes room for an item of the given weight. Call it holding the gate.
    /// </summary>
    /// <param name="amount">The weighed number of bytes.</param>
    private void Take(long amount)
    {
        this.availableBytes -= amount;
        this.availableItems--;
    }

    /// <summary>
    /// Gives room to the waiters at the head of the queue, in order, for as long as the next one fits.
    /// Call it holding the gate.
    /// </summary>
    /// <param name="granted">The list the waiters given room are added to, created when needed.</param>
    private void GrantWaiters(ref List<Waiter>? granted)
    {
        while (this.waiters.First is { } first && this.Fits(first.Value.Amount))
        {
            this.waiters.RemoveFirst();
            this.Take(first.Value.Amount);
            (granted ??= []).Add(first.Value);
        }
    }

    /// <summary>
    /// Withdraws a waiter whose wait was cancelled before it was given room, then lets any waiter it
    /// was holding back start.
    /// </summary>
    /// <param name="waiter">The waiter to withdraw.</param>
    /// <param name="cancellationToken">The token that was cancelled.</param>
    private void Cancel(Waiter waiter, CancellationToken cancellationToken)
    {
        List<Waiter>? granted = null;

        lock (this.gate)
        {
            if (waiter.Node?.List is null)
            {
                return;
            }

            this.waiters.Remove(waiter.Node);
            this.GrantWaiters(ref granted);
        }

        _ = waiter.Completion.TrySetCanceled(cancellationToken);
        Complete(granted);
    }

    /// <summary>
    /// A caller waiting for room.
    /// </summary>
    /// <param name="amount">The weighed number of bytes the caller waits for.</param>
    private sealed class Waiter(long amount)
    {
        /// <summary>
        /// Gets the weighed number of bytes the caller waits for.
        /// </summary>
        public long Amount { get; } = amount;

        /// <summary>
        /// Gets the wait, completed once the caller is given room or cancelled.
        /// </summary>
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Gets or sets the waiter's place in the queue.
        /// </summary>
        public LinkedListNode<Waiter>? Node { get; set; }
    }
}
