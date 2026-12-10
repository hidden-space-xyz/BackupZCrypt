using BackupZCrypt.Application.Engine;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="MemoryBudget"/>.
/// </summary>
public sealed class MemoryBudgetTests
{
    [Theory]
    [InlineData(0, 1, "capacity")]
    [InlineData(-1, 1, "capacity")]
    [InlineData(1, 0, "items")]
    [InlineData(1, -1, "items")]
    internal void ABudgetMustHoldSomething(long capacity, int items, string parameter)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => new MemoryBudget(capacity, items));

        Assert.Equal(parameter, exception.ParamName);
    }

    [Fact]
    internal void TakingRoomReducesBothBytesAndItemsUntilItIsGivenBack()
    {
        var budget = new MemoryBudget(100, 3);

        Assert.True(budget.TryAcquire(60));
        Assert.True(budget.TryAcquire(40));

        Assert.Equal(0, budget.AvailableBytes);
        Assert.Equal(1, budget.AvailableItems);
        Assert.False(budget.TryAcquire(1));

        budget.Release(60);

        Assert.Equal(60, budget.AvailableBytes);
        Assert.Equal(2, budget.AvailableItems);
    }

    [Fact]
    internal void TheItemCountCapsSmallItems()
    {
        var budget = new MemoryBudget(100, 2);

        Assert.True(budget.TryAcquire(1));
        Assert.True(budget.TryAcquire(1));
        Assert.False(budget.TryAcquire(0));
        Assert.Equal(98, budget.AvailableBytes);
    }

    [Theory]
    [InlineData(101)]
    [InlineData(long.MaxValue)]
    internal void ARequestLargerThanTheBudgetIsWeighedAsTheWholeBudget(long bytes)
    {
        var budget = new MemoryBudget(100, 4);

        Assert.True(budget.TryAcquire(bytes));
        Assert.Equal(0, budget.AvailableBytes);

        budget.Release(bytes);

        Assert.Equal(100, budget.AvailableBytes);
        Assert.Equal(4, budget.AvailableItems);
    }

    [Fact]
    internal void ANegativeRequestTakesNoBytes()
    {
        var budget = new MemoryBudget(100, 4);

        Assert.True(budget.TryAcquire(-50));

        Assert.Equal(100, budget.AvailableBytes);
        Assert.Equal(3, budget.AvailableItems);
    }

    [Fact]
    internal void ReleasingMoreItemsThanWereTakenThrows()
    {
        var budget = new MemoryBudget(100, 2);

        _ = Assert.Throws<InvalidOperationException>(() => budget.Release(0));
        Assert.Equal(2, budget.AvailableItems);
    }

    [Fact]
    internal void ReleasingMoreBytesThanWereTakenThrowsAndChangesNothing()
    {
        var budget = new MemoryBudget(100, 2);
        Assert.True(budget.TryAcquire(10));

        _ = Assert.Throws<InvalidOperationException>(() => budget.Release(20));

        Assert.Equal(90, budget.AvailableBytes);
        Assert.Equal(1, budget.AvailableItems);
    }

    [Fact]
    internal void AnAcquisitionWithRoomCompletesAtOnce()
    {
        var budget = new MemoryBudget(100, 2);

        var acquired = budget.AcquireAsync(100, TestContext.Current.CancellationToken);

        Assert.True(acquired.IsCompletedSuccessfully);
        Assert.Equal(0, budget.AvailableBytes);
    }

    [Fact]
    internal async Task AnAcquisitionWithoutRoomWaitsUntilEnoughIsReleased()
    {
        var budget = new MemoryBudget(100, 4);
        Assert.True(budget.TryAcquire(70));
        Assert.True(budget.TryAcquire(20));

        var waiting = budget.AcquireAsync(50, TestContext.Current.CancellationToken);
        budget.Release(20);

        Assert.False(waiting.IsCompleted);

        budget.Release(70);
        await waiting;

        Assert.Equal(50, budget.AvailableBytes);
        Assert.Equal(3, budget.AvailableItems);
    }

    [Fact]
    internal async Task WaitersAreServedInArrivalOrderAndSmallOnesNeverOvertakeALargeOne()
    {
        var budget = new MemoryBudget(100, 10);
        Assert.True(budget.TryAcquire(90));

        var large = budget.AcquireAsync(80, TestContext.Current.CancellationToken);
        var small = budget.AcquireAsync(5, TestContext.Current.CancellationToken);

        Assert.False(small.IsCompleted);
        Assert.False(budget.TryAcquire(5));

        budget.Release(90);
        await Task.WhenAll(large, small);

        Assert.Equal(15, budget.AvailableBytes);
    }

    [Fact]
    internal async Task OneReleaseGrantsEveryWaiterAtTheHeadThatFits()
    {
        var budget = new MemoryBudget(100, 10);
        Assert.True(budget.TryAcquire(100));

        var first = budget.AcquireAsync(30, TestContext.Current.CancellationToken);
        var second = budget.AcquireAsync(30, TestContext.Current.CancellationToken);
        var third = budget.AcquireAsync(50, TestContext.Current.CancellationToken);

        budget.Release(100);
        await Task.WhenAll(first, second);

        Assert.False(third.IsCompleted);
        Assert.Equal(40, budget.AvailableBytes);

        budget.Release(30);
        await third;

        Assert.Equal(20, budget.AvailableBytes);
    }

    [Fact]
    internal async Task AWaitingItemCountIsGrantedWhenAnItemIsReleased()
    {
        var budget = new MemoryBudget(1000, 1);
        Assert.True(budget.TryAcquire(1));

        var waiting = budget.AcquireAsync(1, TestContext.Current.CancellationToken);

        Assert.False(waiting.IsCompleted);

        budget.Release(1);
        await waiting;

        Assert.Equal(0, budget.AvailableItems);
    }

    [Fact]
    internal async Task CancellingAWaitHoldsNoRoomAndLetsTheWaitersBehindItStart()
    {
        var budget = new MemoryBudget(100, 10);
        Assert.True(budget.TryAcquire(60));
        using var cancellation = new CancellationTokenSource();

        var blocked = budget.AcquireAsync(80, cancellation.Token);
        var behind = budget.AcquireAsync(30, TestContext.Current.CancellationToken);

        Assert.False(behind.IsCompleted);

        await cancellation.CancelAsync();

        var exception = await Assert.ThrowsAsync<TaskCanceledException>(() => blocked);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        await behind;
        Assert.Equal(10, budget.AvailableBytes);
        Assert.Equal(8, budget.AvailableItems);
    }

    [Fact]
    internal async Task AnAlreadyCancelledWaitThrowsWithoutQueueing()
    {
        var budget = new MemoryBudget(100, 10);
        Assert.True(budget.TryAcquire(100));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => budget.AcquireAsync(10, cancellation.Token));

        budget.Release(100);

        Assert.Equal(100, budget.AvailableBytes);
        Assert.True(budget.TryAcquire(100));
    }

    [Fact]
    internal async Task AnAlreadyCancelledTokenDoesNotStopAnAcquisitionThatHasRoom()
    {
        var budget = new MemoryBudget(100, 10);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await budget.AcquireAsync(10, cancellation.Token);

        Assert.Equal(90, budget.AvailableBytes);
    }

    [Fact]
    internal async Task CancellingAfterTheRoomWasGrantedKeepsTheRoomHeld()
    {
        var budget = new MemoryBudget(100, 10);
        Assert.True(budget.TryAcquire(100));
        using var cancellation = new CancellationTokenSource();

        var waiting = budget.AcquireAsync(40, cancellation.Token);
        budget.Release(100);
        await cancellation.CancelAsync();
        await waiting;

        Assert.Equal(60, budget.AvailableBytes);
        budget.Release(40);
        Assert.Equal(100, budget.AvailableBytes);
    }

    [Fact]
    internal async Task ConcurrentUseNeverOverdrawsTheBudgetAndEndsWhereItStarted()
    {
        var budget = new MemoryBudget(1000, 5);
        var held = 0L;
        var maximumHeld = 0L;

        await Task.WhenAll(
            Enumerable.Range(0, 8).Select(worker => Task.Run(
                async () =>
                {
                    for (var round = 0; round < 50; round++)
                    {
                        var size = ((worker * 50) + round) % 400;
                        await budget.AcquireAsync(size, TestContext.Current.CancellationToken);
                        var now = Interlocked.Add(ref held, size);
                        InterlockedMax(ref maximumHeld, now);
                        _ = Interlocked.Add(ref held, -size);
                        budget.Release(size);
                    }
                },
                TestContext.Current.CancellationToken
            ))
        );

        Assert.True(Volatile.Read(ref maximumHeld) <= 1000);
        Assert.Equal(1000, budget.AvailableBytes);
        Assert.Equal(5, budget.AvailableItems);
    }

    private static void InterlockedMax(ref long target, long value)
    {
        var current = Volatile.Read(ref target);

        while (value > current)
        {
            var observed = Interlocked.CompareExchange(ref target, value, current);

            if (observed == current)
            {
                return;
            }

            current = observed;
        }
    }
}
