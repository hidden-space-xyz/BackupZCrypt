using Avalonia.Controls;
using Avalonia.Input.Platform;

using BackupZCrypt.Desktop.Platform;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Platform;

/// <summary>
/// Tests the clipboard adapter against the headless platform's clipboard: plain text stays, a copied secret is
/// cleared once its lifetime has passed, but never when the user has copied something else since, and a cancelled
/// or superseded clear never runs.
/// </summary>
/// <remarks>
/// The claims that something does not happen are checked for ten times the secret's lifetime, by which time the
/// clear it would have made has long been due.
/// </remarks>
/// <param name="session">The headless session whose clipboard is written.</param>
public sealed class ClipboardServiceTests(HeadlessSession session)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds(10);

    private static readonly TimeSpan Observation = Lifetime * 10;

    [Fact]
    internal async Task PlainTextIsPlacedOnTheClipboardAndStaysThere()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            using var service = new ClipboardService(() => clipboard, Lifetime);

            await service.SetTextAsync("C:\\Backups\\Photos");

            await UiWait.HoldsForAsync(
                async () => await clipboard.TryGetTextAsync() == "C:\\Backups\\Photos",
                Observation,
                "the copied path stays on the clipboard"
            );
        });
    }

    [Fact]
    internal async Task SecretIsClearedOnceItsLifetimeHasPassed()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            using var service = new ClipboardService(() => clipboard, Lifetime);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");

            Assert.Equal("Quartz-Meadow-Lantern", await clipboard.TryGetTextAsync());
            await UiWait.UntilAsync(async () => await clipboard.TryGetTextAsync() is null, "the secret is cleared");
        });
    }

    [Fact]
    internal async Task SecretIsLeftAloneWhenTheUserCopiedSomethingElseSince()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            using var service = new ClipboardService(() => clipboard, Lifetime);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            await clipboard.SetTextAsync("a note the user copied");

            await UiWait.HoldsForAsync(
                async () => await clipboard.TryGetTextAsync() == "a note the user copied",
                Observation,
                "what the user copied stays on the clipboard"
            );
        });
    }

    [Fact]
    internal async Task CopyingAnotherSecretCancelsTheClearOfThePreviousOne()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            using var service = new ClipboardService(() => clipboard, Lifetime);

            await service.SetSensitiveTextAsync("first-secret");
            await service.SetSensitiveTextAsync("second-secret");
            await clipboard.SetTextAsync("first-secret");

            await UiWait.HoldsForAsync(
                async () => await clipboard.TryGetTextAsync() == "first-secret",
                Observation,
                "the text copied after the second secret is not cleared by the first secret's timer"
            );
        });
    }

    [Fact]
    internal async Task DisposingCancelsThePendingClear()
    {
        await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);
            var clipboard = await EmptyClipboardOfAsync(host.Window);
            var service = new ClipboardService(() => clipboard, Lifetime);

            await service.SetSensitiveTextAsync("Quartz-Meadow-Lantern");
            service.Dispose();
            service.Dispose();

            await UiWait.HoldsForAsync(
                async () => await clipboard.TryGetTextAsync() == "Quartz-Meadow-Lantern",
                Observation,
                "the secret stays after the service was disposed"
            );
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
            using var service = new ClipboardService(() => null, Lifetime);

            await service.SetTextAsync("plain");
            await service.SetSensitiveTextAsync("secret");

            await UiWait.HoldsForAsync(
                async () => await clipboard.TryGetTextAsync() == "untouched",
                Observation,
                "the platform clipboard is untouched"
            );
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
            await service.SetTextAsync("no main window to copy through");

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
}
