using Avalonia.Threading;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// Waits on the UI thread for a condition that background work or queued dispatcher jobs will make true,
/// running the pending jobs and yielding between checks, and failing the test after a bounded time instead of
/// hanging it.
/// </summary>
internal static class UiWait
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

    public static async Task UntilAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + Timeout;

        while (true)
        {
            Dispatcher.UIThread.RunJobs();

            if (condition())
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting until " + description + ".");

            await Task.Delay(PollInterval, TestContext.Current.CancellationToken);
        }
    }

    public static async Task UntilAsync(Func<Task<bool>> condition, string description)
    {
        var deadline = DateTime.UtcNow + Timeout;

        while (true)
        {
            Dispatcher.UIThread.RunJobs();

            if (await condition())
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting until " + description + ".");

            await Task.Delay(PollInterval, TestContext.Current.CancellationToken);
        }
    }

    public static async Task CompletionAsync(Task task, string description)
    {
        await UntilAsync(() => task.IsCompleted, description);
        await task;
        Dispatcher.UIThread.RunJobs();
    }
}
