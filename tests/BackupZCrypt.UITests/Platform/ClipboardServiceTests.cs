using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;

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
/// user has copied something else since, and a superseded clear never runs. While another program keeps the
/// clipboard busy, a clear is tried again and a copy is reported as failed.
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
    internal async Task SecretIsCopiedWithTheMarkersOfThePlatform()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            using var service = new ClipboardService(() => clipboard, new FakeTimeProvider());
            var markers = ClipboardService.GetSecretMarkers(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());

            Assert.True(await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern"));

            using var copied = await clipboard.TryGetDataAsync();
            Assert.NotNull(copied);
            var item = Assert.Single(copied.Items);
            Assert.Equal([DataFormat.Text, .. markers.Select(marker => marker.Format)], item.Formats);
            Assert.Equal("Quartz-Meadow-Lantern", await clipboard.TryGetTextAsync());

            foreach (var (format, value) in markers)
            {
                Assert.Equal(value, await clipboard.TryGetValueAsync(format));
            }
        });
    }

    [Fact]
    internal void WindowsMarkerExcludesTheSecretFromTheClipboardHistory()
    {
        var (format, value) = Assert.Single(ClipboardService.GetSecretMarkers(isWindows: true, isMacOS: false));

        Assert.Equal(DataFormat.CreateBytesPlatformFormat("ExcludeClipboardContentFromMonitorProcessing"), format);
        Assert.Equal([1], value);
    }

    [Fact]
    internal void LinuxMarkerIsThePasswordManagerHintWithTheValueSecret()
    {
        var (format, value) = Assert.Single(ClipboardService.GetSecretMarkers(isWindows: false, isMacOS: false));

        Assert.Equal(DataFormat.CreateBytesPlatformFormat("x-kde-passwordManagerHint"), format);
        Assert.Equal("secret"u8.ToArray(), value);
    }

    [Fact]
    internal void MacOSMarkersAreTheConcealedAndTransientTypes()
    {
        DataFormat[] expected =
        [
            DataFormat.CreateBytesPlatformFormat("org.nspasteboard.ConcealedType"),
            DataFormat.CreateBytesPlatformFormat("org.nspasteboard.TransientType"),
        ];

        var markers = ClipboardService.GetSecretMarkers(isWindows: false, isMacOS: true);

        Assert.Equal(expected, markers.Select(marker => marker.Format));
        Assert.All(markers, marker => Assert.Equal([1], marker.Value));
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
    internal async Task OverlappingCopiesLeaveOnlyTheClearOfTheLastOnePending()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            using var service = new ClipboardService(() => clipboard, time);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            var copies = new List<Task<bool>>();
            var clears = new List<Task<bool>?>();

            for (var repeat = 0; repeat < 3; repeat++)
            {
                copies.Add(service.SetSensitiveTextAsync("Quartz-Meadow-Lantern"));
                clears.Add(service.ScheduledClear);
            }

            Assert.All(await Task.WhenAll(copies), Assert.True);
            time.Advance(TimeSpan.FromSeconds(20));
            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            time.Advance(ClipboardService.SensitiveTextLifetime - TimeSpan.FromTicks(1));

            foreach (var clear in clears)
            {
                Assert.False(await FinishedClearAsync(clear));
            }

            Assert.Equal("Quartz-Meadow-Lantern", await clipboard.TryGetTextAsync());

            time.Advance(TimeSpan.FromTicks(1));

            Assert.True(await FinishedClearAsync(service.ScheduledClear));
            Assert.Null(await clipboard.TryGetTextAsync());
        });
    }

    [Theory]
    [InlineData(typeof(COMException))]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(OperationCanceledException))]
    internal async Task FailedClearIsTriedAgainUntilItSucceeds(Type failure)
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            var attempts = 0;
            var busy = BusyClipboard.Over(clipboard, () => ++attempts < 3 ? FailureOf(failure) : Task.CompletedTask);
            using var service = new ClipboardService(() => busy, time);

            Assert.True(await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern"));
            time.Advance(ClipboardService.SensitiveTextLifetime);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, attempts);

            time.Advance(ClipboardService.ClearRetryInterval - TimeSpan.FromTicks(1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, attempts);

            time.Advance(TimeSpan.FromTicks(1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, attempts);
            Assert.False(service.ScheduledClear?.IsCompleted);
            Assert.Equal("Quartz-Meadow-Lantern", await clipboard.TryGetTextAsync());

            time.Advance(ClipboardService.ClearRetryInterval);

            Assert.True(await FinishedClearAsync(service.ScheduledClear));
            Assert.Null(await clipboard.TryGetTextAsync());
        });
    }

    [Theory]
    [InlineData(typeof(COMException))]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(OperationCanceledException))]
    internal async Task FailedCopyIsReportedAndLeavesTheClearOfThePreviousSecretPending(Type failure)
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            var isBusy = false;
            var busy = BusyClipboard.Over(
                clipboard,
                () => Task.CompletedTask,
                () => isBusy ? FailureOf(failure) : Task.CompletedTask
            );
            using var service = new ClipboardService(() => busy, time);

            Assert.True(await service.SetSensitiveTextAsync("first-secret"));
            var firstClear = service.ScheduledClear;
            time.Advance(TimeSpan.FromTicks(1));
            isBusy = true;

            Assert.False(await service.SetSensitiveTextAsync("second-secret"));
            Assert.Same(firstClear, service.ScheduledClear);
            Assert.False(firstClear?.IsCompleted);
            Assert.Equal("first-secret", await clipboard.TryGetTextAsync());

            time.Advance(ClipboardService.SensitiveTextLifetime - TimeSpan.FromTicks(1));

            Assert.True(await FinishedClearAsync(firstClear));
            Assert.Null(await clipboard.TryGetTextAsync());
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
    internal async Task DisposingClearsASecretWhoseClearHasFailed()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var time = new FakeTimeProvider();
            var attempts = 0;
            var busy = BusyClipboard.Over(
                clipboard,
                () => ++attempts < 2 ? FailureOf(typeof(COMException)) : Task.CompletedTask
            );
            var service = new ClipboardService(() => busy, time);

            Assert.True(await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern"));
            time.Advance(ClipboardService.SensitiveTextLifetime);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, attempts);
            service.Dispose();

            Assert.Equal(2, attempts);
            Assert.Null(await clipboard.TryGetTextAsync());
            Assert.False(await FinishedClearAsync(service.ScheduledClear));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal async Task DisposingIgnoresAClipboardThatCannotBeCleared(bool failsLater)
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var attempts = 0;
            var busy = BusyClipboard.Over(
                clipboard,
                async () =>
                {
                    attempts++;

                    if (failsLater)
                    {
                        await Task.Yield();
                    }

                    await FailureOf(typeof(COMException));
                }
            );
            var service = new ClipboardService(() => busy, new FakeTimeProvider());

            Assert.True(await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern"));
            service.Dispose();

            Assert.Equal(1, attempts);
            Assert.False(await FinishedClearAsync(service.ScheduledClear));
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
            using var service = new ClipboardService(() => null, new FakeTimeProvider());

            Assert.False(await service.SetSensitiveTextAsync("secret"));

            Assert.Null(service.ScheduledClear);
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

    private static Task FailureOf(Type exception)
    {
        return Task.FromException((Exception)Activator.CreateInstance(exception)!);
    }

    /// <summary>
    /// A clipboard whose content can be read, and written if told so, only once it is free, as while another
    /// program has it open.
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

        private Func<Task>? whenWritable;

        public static IClipboard Over(IClipboard inner, Func<Task> whenFree, Func<Task>? whenWritable = null)
        {
            var clipboard = Create<IClipboard, BusyClipboard>();
            var proxy = Assert.IsType<BusyClipboard>(clipboard, exactMatch: false);
            proxy.inner = inner;
            proxy.whenFree = whenFree;
            proxy.whenWritable = whenWritable;
            return clipboard;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                nameof(IClipboard.TryGetDataAsync) => this.ReadAsync(),
                nameof(IClipboard.SetDataAsync) when this.whenWritable is not null => this.WriteAsync((IAsyncDataTransfer?)args?[0]),
                _ => targetMethod?.Invoke(this.inner, args),
            };
        }

        private async Task<IAsyncDataTransfer?> ReadAsync()
        {
            await this.whenFree!();
            return await this.inner!.TryGetDataAsync();
        }

        private async Task WriteAsync(IAsyncDataTransfer? dataTransfer)
        {
            await this.whenWritable!();
            await this.inner!.SetDataAsync(dataTransfer);
        }
    }
}
