using BackupZCrypt.TestUtilities.Threading;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Runs code as if on a UI thread with a given dispatcher, and drains a <see cref="ManualSynchronizationContext"/>
/// that plays that dispatcher.
/// </summary>
internal static class SynchronizationContexts
{
    /// <summary>
    /// Runs <paramref name="action"/> with <paramref name="context"/> installed as the current context, so
    /// whatever it captures marshals back to <paramref name="context"/>, then restores the previous one.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="context">The context to install, or <see langword="null"/> for none.</param>
    /// <param name="action">The code to run.</param>
    /// <returns>The result of <paramref name="action"/>.</returns>
    public static T RunWithin<T>(SynchronizationContext? context, Func<T> action)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);

        try
        {
            return action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> with <paramref name="context"/> installed as the current context, then
    /// restores the previous one.
    /// </summary>
    /// <param name="context">The context to install, or <see langword="null"/> for none.</param>
    /// <param name="action">The code to run.</param>
    public static void RunWithin(SynchronizationContext? context, Action action)
    {
        _ = RunWithin(
            context,
            () =>
            {
                action();
                return true;
            }
        );
    }

    /// <summary>
    /// Runs the callbacks posted to <paramref name="context"/> until <paramref name="task"/> completes,
    /// yielding whenever nothing is queued, then observes its outcome.
    /// </summary>
    /// <param name="context">The context to drain.</param>
    /// <param name="task">The task whose continuations were captured by <paramref name="context"/>.</param>
    /// <returns>A task that completes with <paramref name="task"/>.</returns>
    public static async Task DrainUntilCompletedAsync(this ManualSynchronizationContext context, Task task)
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        while (!task.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (context.RunPending() is 0)
            {
                await Task.Yield();
            }
        }

        await task;
    }
}
