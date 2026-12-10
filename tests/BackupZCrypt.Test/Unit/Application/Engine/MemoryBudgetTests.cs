using BackupZCrypt.Application.Engine;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="MemoryBudget"/>, the weighted semaphore that bounds the bytes and items a
/// run holds in flight: it must serve waiters strictly in arrival order, never lose room to a
/// cancelled wait, and refuse to be released past what was taken.
/// </summary>
public sealed class MemoryBudgetTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 1)]
    internal void Constructor_CapacityOrItemsNotPositive_IsRefused(long capacity, int items)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryBudget(capacity, items));
    }

    [Fact]
    internal void TryAcquire_TakesRoomUntilTheBytesOrTheItemsRunOut()
    {
        MemoryBudget budget = new(10, 3);

        Assert.Multiple(
            () => Assert.True(budget.TryAcquire(6)),
            () => Assert.False(budget.TryAcquire(5)),
            () => Assert.True(budget.TryAcquire(4)),
            () => Assert.False(budget.TryAcquire(1)),
            () => Assert.Equal(0, budget.AvailableBytes),
            () => Assert.Equal(1, budget.AvailableItems)
        );
    }

    [Fact]
    internal void TryAcquire_AnItemCountExhausted_RefusesEvenAnEmptyItem()
    {
        MemoryBudget budget = new(100, 1);
        Assert.True(budget.TryAcquire(1));

        Assert.False(budget.TryAcquire(0));
    }

    [Fact]
    internal void TryAcquire_RequestLargerThanTheWholeBudget_TakesTheWholeBudget()
    {
        MemoryBudget budget = new(10, 4);

        Assert.True(budget.TryAcquire(1_000));
        Assert.Equal(0, budget.AvailableBytes);

        budget.Release(1_000);
        Assert.Equal(10, budget.AvailableBytes);
    }

    [Fact]
    internal async Task AcquireAsync_RoomFree_CompletesAtOnce()
    {
        MemoryBudget budget = new(10, 2);

        var acquiring = budget.AcquireAsync(5, TestContext.Current.CancellationToken);

        Assert.True(acquiring.IsCompletedSuccessfully);
        await acquiring;
        Assert.Equal(5, budget.AvailableBytes);
    }

    [Fact]
    internal async Task AcquireAsync_WaitersAreServedInArrivalOrderEvenWhenALaterOneWouldFit()
    {
        MemoryBudget budget = new(10, 10);
        Assert.True(budget.TryAcquire(8));

        var large = budget.AcquireAsync(6, TestContext.Current.CancellationToken);
        var small = budget.AcquireAsync(1, TestContext.Current.CancellationToken);
        var overtaking = budget.TryAcquire(1);

        Assert.Multiple(
            () => Assert.False(large.IsCompleted),
            () => Assert.False(small.IsCompleted),
            () => Assert.False(overtaking, "A caller took room ahead of the queue.")
        );

        budget.Release(8);
        await Task.WhenAll(large, small).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(3, budget.AvailableBytes);
    }

    [Fact]
    internal async Task AcquireAsync_ReleaseThatMakesRoomForOnlyTheFirstWaiter_LeavesTheNextWaiting()
    {
        MemoryBudget budget = new(10, 10);
        Assert.True(budget.TryAcquire(10));

        var first = budget.AcquireAsync(6, TestContext.Current.CancellationToken);
        var second = budget.AcquireAsync(6, TestContext.Current.CancellationToken);
        budget.Release(10);
        await first.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.False(second.IsCompleted);

        budget.Release(6);
        await second.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    internal async Task AcquireAsync_CancelledWhileWaiting_HoldsNoRoomAndLetsTheWaitersBehindItStart()
    {
        MemoryBudget budget = new(10, 10);
        Assert.True(budget.TryAcquire(5));
        using CancellationTokenSource cancellation = new();

        var blocked = budget.AcquireAsync(8, cancellation.Token);
        var behind = budget.AcquireAsync(5, TestContext.Current.CancellationToken);
        Assert.False(behind.IsCompleted);

        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked);
        await behind.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, budget.AvailableBytes);
    }

    [Fact]
    internal async Task AcquireAsync_TokenAlreadyCancelledAndNoRoom_IsRefusedWithoutQueueing()
    {
        MemoryBudget budget = new(10, 1);
        Assert.True(budget.TryAcquire(1));

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => budget.AcquireAsync(1, new CancellationToken(canceled: true))
        );

        budget.Release(1);
        Assert.True(budget.TryAcquire(1));
    }

    [Fact]
    internal async Task AcquireAsync_CancelledAfterBeingGivenRoom_KeepsTheRoom()
    {
        MemoryBudget budget = new(10, 10);
        Assert.True(budget.TryAcquire(10));
        using CancellationTokenSource cancellation = new();

        var waiting = budget.AcquireAsync(4, cancellation.Token);
        budget.Release(10);
        await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        Assert.Equal(6, budget.AvailableBytes);
    }

    [Fact]
    internal void Release_MoreThanWasTaken_IsRefused()
    {
        MemoryBudget budget = new(10, 2);
        Assert.True(budget.TryAcquire(4));

        Assert.Multiple(
            () => Assert.Throws<InvalidOperationException>(() => budget.Release(5)),
            () => Assert.Equal(6, budget.AvailableBytes)
        );

        budget.Release(4);
        _ = Assert.Throws<InvalidOperationException>(() => budget.Release(0));
    }

    [Fact]
    internal async Task ManyCallersAtOnce_NeverHoldMoreThanTheBudgetAndAllFinish()
    {
        MemoryBudget budget = new(16, 3);
        var held = 0L;
        var items = 0;
        var exceeded = false;

        await Task.WhenAll(
            Enumerable.Range(0, 200).Select(index => Task.Run(async () =>
            {
                var size = (index % 7) + 1;
                await budget.AcquireAsync(size, TestContext.Current.CancellationToken);
                var nowHeld = Interlocked.Add(ref held, size);
                var nowItems = Interlocked.Increment(ref items);
                exceeded |= nowHeld > 16 || nowItems > 3;
                await Task.Yield();
                _ = Interlocked.Add(ref held, -size);
                _ = Interlocked.Decrement(ref items);
                budget.Release(size);
            }))
        ).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.False(exceeded, "More than the budget was held at once."),
            () => Assert.Equal(16, budget.AvailableBytes),
            () => Assert.Equal(3, budget.AvailableItems)
        );
    }
}
