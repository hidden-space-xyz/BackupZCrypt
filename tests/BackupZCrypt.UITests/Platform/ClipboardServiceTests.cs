using System.Diagnostics.CodeAnalysis;
using System.Reflection;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;

using BackupZCrypt.Desktop.Platform;
using BackupZCrypt.UITests.Headless;

using Microsoft.Extensions.Time.Testing;

namespace BackupZCrypt.UITests.Platform;

/// <summary>
/// Tests the clipboard adapter against the headless platform's clipboard: a copied secret is cleared once its
/// lifetime has passed, or at once when the service is disposed of as the application exits, but never when the
/// user has copied something else since, and a superseded clear never runs.
/// </summary>
/// <remarks>
/// The secret's lifetime is measured on a fake clock the tests advance, and every claim that something does not
/// happen is checked once the clear that would have done it has finished.
/// </remarks>
/// <param name="session">The headless session whose clipboard is written.</param>
public sealed class ClipboardServiceTests(HeadlessSession session)
{
    [Fact]
    internal async Task SecretIsClearedOnceItsLifetimeHasPassed()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            using var service = new ClipboardService(() => clipboard, time);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            time.Advance(ClipboardService.SensitiveTextLifetime - TimeSpan.FromTicks(1));

            Assert.False(service.ScheduledClear?.IsCompleted);
            Assert.Equal("Quartz-Meadow-Lantern", await clipboard.TryGetTextAsync());

            time.Advance(TimeSpan.FromTicks(1));

            Assert.True(await FinishedClearAsync(service.ScheduledClear));
            Assert.Null(await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task SecretIsLeftAloneWhenTheUserCopiedSomethingElseSince()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            using var service = new ClipboardService(() => clipboard, time);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            await clipboard.SetTextAsync("a note the user copied");
            time.Advance(ClipboardService.SensitiveTextLifetime);

            Assert.True(await FinishedClearAsync(service.ScheduledClear));
            Assert.Equal("a note the user copied", await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task CopyingAnotherSecretCancelsTheClearOfThePreviousOne()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            using var service = new ClipboardService(() => clipboard, time);

            await service.SetSensitiveTextAsync("first-secret");
            var firstClear = service.ScheduledClear;
            await service.SetSensitiveTextAsync("second-secret");
            await clipboard.SetTextAsync("first-secret");
            time.Advance(ClipboardService.SensitiveTextLifetime);

            Assert.False(await FinishedClearAsync(firstClear));
            Assert.True(await FinishedClearAsync(service.ScheduledClear));
            Assert.Equal("first-secret", await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task DisposingClearsAPendingSecretAtOnce()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            var service = new ClipboardService(() => clipboard, time);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            service.Dispose();
            service.Dispose();

            Assert.Null(await clipboard.TryGetTextAsync());
            Assert.False(await FinishedClearAsync(service.ScheduledClear));
        });
    }

    [Fact]
    internal async Task DisposingClearsAPendingSecretAfterTheWindowHasClosed()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var service = new ClipboardService(() => host.Window.Clipboard, new FakeTimeProvider());

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            host.Window.Close();
            Assert.Null(host.Window.Clipboard);
            service.Dispose();

            Assert.Null(await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task DisposingLeavesAloneWhatTheUserCopiedSince()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var service = new ClipboardService(() => clipboard, new FakeTimeProvider());

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            await clipboard.SetTextAsync("a note the user copied");
            service.Dispose();

            Assert.Equal("a note the user copied", await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task DisposingOnceTheSecretWasClearedDoesNotTouchTheClipboardAgain()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            var service = new ClipboardService(() => clipboard, time);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            time.Advance(ClipboardService.SensitiveTextLifetime);
            Assert.True(await FinishedClearAsync(service.ScheduledClear));
            await clipboard.SetTextAsync("Quartz-Meadow-Lantern");
            service.Dispose();

            Assert.Equal("Quartz-Meadow-Lantern", await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task DisposingWaitsForAClipboardAnotherProgramIsUsing()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var busy = BusyClipboard.Over(clipboard, static async () => await Task.Yield());
            var service = new ClipboardService(() => busy, new FakeTimeProvider());

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            service.Dispose();

            Assert.Null(await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task DisposingGivesUpOnAClipboardThatIsNeverFree()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            var busy = BusyClipboard.Over(
                clipboard,
                () =>
                {
                    Dispatcher.UIThread.Post(() => time.Advance(ClipboardService.ExitClearTimeout));
                    return new TaskCompletionSource().Task;
                }
            );
            var service = new ClipboardService(() => busy, time);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            service.Dispose();

            Assert.Equal("Quartz-Meadow-Lantern", await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task WithoutAClipboardNothingIsWritten()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            await clipboard.SetTextAsync("untouched");
            var time = new FakeTimeProvider();
            using var service = new ClipboardService(() => null, time);

            await service.SetSensitiveTextAsync("secret");
            time.Advance(ClipboardService.SensitiveTextLifetime);

            Assert.True(await FinishedClearAsync(service.ScheduledClear));
            Assert.Equal("untouched", await clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task DefaultInstanceWritesNothingWithoutADesktopMainWindow()
    {
        var text = await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            using var service = new ClipboardService();

            Assert.Null(Avalonia.Application.Current?.ApplicationLifetime);
            await service.SetSensitiveTextAsync("no main window to copy through");

            return await clipboard.TryGetTextAsync();
        });

        Assert.Null(text);
    }

    private static async Task<IClipboard> EmptyClipboardOfAsync(Window window)
    {
        var clipboard = window.Clipboard;
        Assert.NotNull(clipboard);
        await clipboard.ClearAsync();
        return clipboard;
    }

    private static async Task<bool> FinishedClearAsync(Task<bool>? clear)
    {
        Assert.NotNull(clear);
        await UiWait.CompletionAsync(clear, "the scheduled clear finishes");
        return await clear;
    }

    /// <summary>
    /// A clipboard whose content can be read only once it is free, as while another program has it open.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1852:Seal internal types",
        Justification = "DispatchProxy derives the proxy it creates from this class."
    )]
    private class BusyClipboard : DispatchProxy
    {
        private IClipboard? inner;

        private Func<Task>? whenFree;

        public static IClipboard Over(IClipboard inner, Func<Task> whenFree)
        {
            var clipboard = Create<IClipboard, BusyClipboard>();
            var proxy = Assert.IsType<BusyClipboard>(clipboard, exactMatch: false);
            proxy.inner = inner;
            proxy.whenFree = whenFree;
            return clipboard;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name is nameof(IClipboard.TryGetDataAsync)
                ? this.ReadAsync()
                : targetMethod?.Invoke(this.inner, args);
        }

        private async Task<IAsyncDataTransfer?> ReadAsync()
        {
            await this.whenFree!();
            return await this.inner!.TryGetDataAsync();
        }
    }
}
