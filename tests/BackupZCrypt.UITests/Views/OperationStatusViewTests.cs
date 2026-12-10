using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.UITests.Headless;
using BackupZCrypt.UITests.Hosting;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the invisible status view each operation page carries: it shows one operation overlay in the window's
/// overlay layer whenever its page's operation leaves the idle phase, removes it once it has closed, and only ever
/// watches the page it is currently attached to.
/// </summary>
/// <param name="session">The headless session the pages are shown in.</param>
public sealed class OperationStatusViewTests(HeadlessSession session)
{
    [Fact]
    internal async Task OperationShowsOneOverlayBoundToThePagesSessionUntilItIsDismissed()
    {
        await session.RunAsync(async () =>
        {
            using var services = new DesktopServices();
            var page = services.Get<CreateBackupViewModel>();
            using var host = TestWindow.Show(new OperationStatusView { DataContext = page });
            var script = new ScriptedOperation();
            var step = script.ThenHold();

            var running = page.Session.RunAsync(script.Run());
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(Overlays(host));
            Assert.Same(page.Session, dialog.DataContext);

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");
            Assert.Same(dialog, Assert.Single(Overlays(host)));

            page.Session.DismissResultCommand.Execute(null);
            await UiWait.UntilAsync(() => Overlays(host).Count == 0, "the overlay is removed");
            Assert.True(dialog.Completion.IsCompleted);
        });
    }

    [Fact]
    internal async Task OperationStartedWhileTheOverlayAnimatesOutGetsAFreshOverlay()
    {
        await session.RunAsync(async () =>
        {
            using var services = new DesktopServices();
            var page = services.Get<CreateBackupViewModel>();
            using var host = TestWindow.Show(new OperationStatusView { DataContext = page });
            var script = new ScriptedOperation().Then(ScriptedOperation.Succeeded());
            var second = script.ThenHold();
            await UiWait.CompletionAsync(page.Session.RunAsync(script.Run()), "the first outcome is shown");
            var first = Assert.Single(Overlays(host));

            page.Session.DismissResultCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("closing", first.Classes);
            var running = page.Session.RunAsync(script.Run());
            Dispatcher.UIThread.RunJobs();
            Assert.Same(first, Assert.Single(Overlays(host)));

            await UiWait.UntilAsync(() => Overlays(host) is [var fresh] && fresh != first, "a fresh overlay replaces the closing one");
            Assert.True(first.Completion.IsCompleted);
            Assert.True(Overlays(host)[0].FindControl<StackPanel>("RunningPanel")?.IsVisible);

            second.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the second outcome is shown");
            page.Session.DismissResultCommand.Execute(null);
            await UiWait.UntilAsync(() => Overlays(host).Count == 0, "the overlay is removed");
        });
    }

    [Fact]
    internal async Task OperationRestartedBeforeTheOverlayReactsKeepsTheSameOverlay()
    {
        await session.RunAsync(async () =>
        {
            using var services = new DesktopServices();
            var page = services.Get<CreateBackupViewModel>();
            using var host = TestWindow.Show(new OperationStatusView { DataContext = page });
            var script = new ScriptedOperation().Then(ScriptedOperation.Succeeded());
            var second = script.ThenHold();
            await UiWait.CompletionAsync(page.Session.RunAsync(script.Run()), "the first outcome is shown");
            var overlay = Assert.Single(Overlays(host));

            page.Session.DismissResultCommand.Execute(null);
            var running = page.Session.RunAsync(script.Run());
            Dispatcher.UIThread.RunJobs();

            Assert.Same(overlay, Assert.Single(Overlays(host)));
            Assert.DoesNotContain("closing", overlay.Classes);
            Assert.True(overlay.FindControl<StackPanel>("RunningPanel")?.IsVisible);
            Assert.False(overlay.FindControl<StackPanel>("ResultPanel")?.IsVisible);

            second.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the second outcome is shown");
        });
    }

    [Fact]
    internal async Task ViewRemovedFromTheWindowStopsWatchingItsPage()
    {
        await session.RunAsync(async () =>
        {
            using var services = new DesktopServices();
            var page = services.Get<CreateBackupViewModel>();
            var view = new OperationStatusView { DataContext = page };
            using var host = TestWindow.Show(new Border { Child = view });
            ((Border)host.Window.Content!).Child = null;
            Dispatcher.UIThread.RunJobs();
            var script = new ScriptedOperation().Then(ScriptedOperation.Succeeded());

            await UiWait.CompletionAsync(page.Session.RunAsync(script.Run()), "the outcome is reached");

            Assert.Empty(Overlays(host));
        });
    }

    [Fact]
    internal async Task ViewFollowsThePageItIsGiven()
    {
        await session.RunAsync(async () =>
        {
            using var services = new DesktopServices();
            var previous = services.Get<CreateBackupViewModel>();
            var current = services.Get<VerifyBackupViewModel>();
            var view = new OperationStatusView { DataContext = previous };
            using var host = TestWindow.Show(view);

            view.DataContext = current;
            await UiWait.CompletionAsync(
                previous.Session.RunAsync(new ScriptedOperation().Then(ScriptedOperation.Succeeded()).Run()),
                "the previous page's outcome is reached"
            );
            Assert.Empty(Overlays(host));

            await UiWait.CompletionAsync(
                current.Session.RunAsync(new ScriptedOperation().Then(ScriptedOperation.Succeeded()).Run()),
                "the current page's outcome is reached"
            );
            Assert.Same(current.Session, Assert.Single(Overlays(host)).DataContext);
        });
    }

    [Fact]
    internal async Task ViewOutsideAWindowShowsNothingUntilItIsShown()
    {
        await session.RunAsync(async () =>
        {
            using var services = new DesktopServices();
            var page = services.Get<CreateBackupViewModel>();
            var view = new OperationStatusView { DataContext = page };
            var script = new ScriptedOperation();
            var step = script.ThenHold();

            var running = page.Session.RunAsync(script.Run());
            using var host = TestWindow.Show(view);
            Assert.Empty(Overlays(host));

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");

            Assert.Same(page.Session, Assert.Single(Overlays(host)).DataContext);
        });
    }

    private static List<OperationDialog> Overlays(TestWindow host)
    {
        var layer = OverlayLayer.GetOverlayLayer(host.Window);
        Assert.NotNull(layer);
        return [.. layer.Children.OfType<OperationDialog>()];
    }
}
