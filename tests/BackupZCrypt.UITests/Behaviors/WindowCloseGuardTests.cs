using Avalonia.Controls;

using BackupZCrypt.Desktop.Behaviors;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Behaviors;

/// <summary>
/// Tests the guard that keeps a window open while an operation runs: it refuses only the closes the user asks for
/// through the window, evaluates its condition at the moment of the close, and never stands in the way of a
/// programmatic close or a shutdown.
/// </summary>
/// <param name="session">The headless session the guarded windows are shown in.</param>
public sealed class WindowCloseGuardTests(HeadlessSession session)
{
    [Fact]
    internal async Task OpenGivesNoGuardForAVisualOutsideAWindow()
    {
        var guard = await session.RunAsync(() => WindowCloseGuard.Open(new Border(), () => true));

        Assert.Null(guard);
    }

    [Fact]
    internal async Task UserCloseIsRefusedOnlyWhileTheConditionHolds()
    {
        var (refusedWhileBlocking, stillOpen, refusedAfterwards) = await session.RunAsync(() =>
        {
            var content = new Border();
            using var host = TestWindow.Show(content, 300, 200);
            var blocking = true;
            using var guard = WindowCloseGuard.Open(content, () => blocking);
            Assert.NotNull(guard);

            var refused = UserClose.IsRefused(host.Window);
            var open = host.Window.IsVisible;
            blocking = false;

            return (refused, open, UserClose.IsRefused(host.Window));
        });

        Assert.True(refusedWhileBlocking);
        Assert.True(stillOpen);
        Assert.False(refusedAfterwards);
    }

    [Theory]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OSShutdown)]
    [InlineData(WindowCloseReason.OwnerWindowClosing)]
    internal async Task ShutdownAndOwnerClosesAreNeverRefused(WindowCloseReason reason)
    {
        var refused = await session.RunAsync(() =>
        {
            var content = new Border();
            using var host = TestWindow.Show(content, 300, 200);
            using var guard = WindowCloseGuard.Open(content, () => true);

            return UserClose.IsRefused(host.Window, reason);
        });

        Assert.False(refused);
    }

    [Fact]
    internal async Task ProgrammaticCloseIsNeverRefused()
    {
        var (closed, visible) = await session.RunAsync(() =>
        {
            var content = new Border();
            using var host = TestWindow.Show(content, 300, 200);
            using var guard = WindowCloseGuard.Open(content, () => true);
            var closedCount = 0;
            host.Window.Closed += (_, _) => closedCount++;

            host.Window.Close();

            return (closedCount, host.Window.IsVisible);
        });

        Assert.Equal(1, closed);
        Assert.False(visible);
    }

    [Fact]
    internal async Task DisposedGuardNoLongerRefuses()
    {
        var refused = await session.RunAsync(() =>
        {
            var content = new Border();
            using var host = TestWindow.Show(content, 300, 200);
            var guard = WindowCloseGuard.Open(content, () => true);
            Assert.NotNull(guard);

            guard.Dispose();

            return UserClose.IsRefused(host.Window);
        });

        Assert.False(refused);
    }
}
