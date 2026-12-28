using System.Runtime.InteropServices;

using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;

using BackupZCrypt.Desktop.ViewModels;

namespace BackupZCrypt.Desktop.Platform;

/// <summary>
/// <see cref="IClipboardService"/> implementation that writes text to the main window's clipboard
/// using Avalonia's data-transfer model.
/// </summary>
internal sealed class ClipboardService : IClipboardService, IDisposable
{
    /// <summary>
    /// How long a copied secret stays on the clipboard before it is cleared.
    /// </summary>
    internal static readonly TimeSpan SensitiveTextLifetime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a clear that failed waits before it is tried again.
    /// </summary>
    internal static readonly TimeSpan ClearRetryInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a clipboard another program keeps busy may hold up the exit of the application.
    /// </summary>
    internal static readonly TimeSpan ExitClearTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The format whose presence keeps Windows from adding what is copied to the clipboard history and from
    /// sending it to the user's other devices, whatever its value.
    /// </summary>
    private static readonly DataFormat<byte[]> HistoryExclusionFormat =
        DataFormat.CreateBytesPlatformFormat("ExcludeClipboardContentFromMonitorProcessing");

    /// <summary>
    /// The format that asks the clipboard managers of Linux desktops not to record what is copied, when its value
    /// is <c>secret</c>.
    /// </summary>
    private static readonly DataFormat<byte[]> PasswordManagerHintFormat =
        DataFormat.CreateBytesPlatformFormat("x-kde-passwordManagerHint");

    /// <summary>
    /// The format whose presence tells the clipboard managers of macOS that what is copied is confidential,
    /// whatever its value.
    /// </summary>
    private static readonly DataFormat<byte[]> ConcealedFormat =
        DataFormat.CreateBytesPlatformFormat("org.nspasteboard.ConcealedType");

    /// <summary>
    /// The format whose presence tells the clipboard managers of macOS that what is copied stays only briefly,
    /// whatever its value.
    /// </summary>
    private static readonly DataFormat<byte[]> TransientFormat =
        DataFormat.CreateBytesPlatformFormat("org.nspasteboard.TransientType");

    /// <summary>
    /// The clock the secret lifetime is measured with.
    /// </summary>
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// The pending clear of the last secret copied, cancelled when another secret is copied.
    /// </summary>
    private CancellationTokenSource? pendingClear;

    /// <summary>
    /// Clears the last secret copied from the clipboard it was copied to, or <see langword="null"/> before any
    /// was.
    /// </summary>
    private Func<Task>? clearSecret;

    /// <summary>
    /// Resolves the clipboard to write to, or <see langword="null"/> when there is none.
    /// </summary>
    private readonly Func<IClipboard?> getClipboard;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClipboardService"/> class that writes to the main window's
    /// clipboard and clears a copied secret after thirty seconds.
    /// </summary>
    public ClipboardService()
        : this(GetMainWindowClipboard, TimeProvider.System) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="ClipboardService"/> class with the given clipboard and
    /// clock.
    /// </summary>
    /// <param name="getClipboard">Resolves the clipboard to write to, or <see langword="null"/> when there is none.</param>
    /// <param name="timeProvider">The clock the secret lifetime is measured with.</param>
    internal ClipboardService(Func<IClipboard?> getClipboard, TimeProvider timeProvider)
    {
        this.getClipboard = getClipboard;
        this.timeProvider = timeProvider;
    }

    /// <summary>
    /// Gets the clear scheduled when the last secret was copied, or <see langword="null"/> before any
    /// was: it stays pending while the clipboard cannot be cleared, and resolves to <see langword="true"/> once
    /// the clipboard has been checked, or to <see langword="false"/> when the clear was cancelled first.
    /// </summary>
    internal Task<bool>? ScheduledClear { get; private set; }

    /// <summary>
    /// Gets the formats that ask the programs of a platform not to keep a copied secret, each with the value it is
    /// offered with.
    /// </summary>
    /// <param name="isWindows">Whether the platform is Windows.</param>
    /// <param name="isMacOS">Whether the platform is macOS; one that is neither is treated as a Linux desktop.</param>
    /// <returns>The formats to offer next to the text of the secret.</returns>
    internal static (DataFormat<byte[]> Format, byte[] Value)[] GetSecretMarkers(bool isWindows, bool isMacOS)
    {
        if (isWindows)
        {
            return [(HistoryExclusionFormat, [1])];
        }

        return isMacOS
            ? [(ConcealedFormat, [1]), (TransientFormat, [1])]
            : [(PasswordManagerHintFormat, "secret"u8.ToArray())];
    }

    /// <summary>
    /// Copies the supplied text to a clipboard, marked as a secret that clipboard histories should not keep, unless
    /// the platform refuses the write, as Windows does while another program keeps the clipboard open.
    /// </summary>
    /// <remarks>
    /// The transfer object is disposed only once the clipboard write has completed, by which point the
    /// clipboard holds its own copy of the payload.
    /// </remarks>
    /// <param name="clipboard">The clipboard to write to.</param>
    /// <param name="text">The text to place on the clipboard.</param>
    /// <returns>
    /// A task that resolves to <see langword="true"/> once the clipboard has been updated, or to
    /// <see langword="false"/> when it could not be written.
    /// </returns>
    private static async Task<bool> TrySetTextAsync(IClipboard clipboard, string text)
    {
        var item = DataTransferItem.CreateText(text);

        foreach (var (format, value) in GetSecretMarkers(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS()))
        {
            item.Set(format, value);
        }

        using var dataTransfer = new DataTransfer();
        dataTransfer.Add(item);

        try
        {
            await clipboard.SetDataAsync(dataTransfer);

            return true;
        }
        catch (Exception exception)
            when (exception is TimeoutException or OperationCanceledException or UnauthorizedAccessException or COMException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// Clipboard managers and other programs can read whatever stays on the clipboard, so a copied
    /// password is cleared after the secret lifetime, or when the application exits if that comes first, but
    /// only if the clipboard still holds it: whatever the user copied since is left alone. A clear that fails
    /// is tried again until it succeeds. A clipboard history would keep its own copy, so the password is offered
    /// with the formats that ask each platform to keep it out; a clipboard manager that ignores them may still
    /// keep one.
    /// </para>
    /// <para>
    /// Nothing is copied when no clipboard can be resolved (with the default constructor, when the application
    /// is not running a classic desktop lifetime or its main window exposes no clipboard) or when the platform
    /// refuses the write; the secret copied before is then still cleared when it was due. The clipboard is
    /// resolved only here, because the main window no longer exposes it by the time the application exits.
    /// </para>
    /// <para>
    /// Copies may overlap, as while the user holds the copy keys down, so the new clear takes the place of the
    /// previous one before that one is cancelled, and every clear but the last is cancelled.
    /// </para>
    /// </remarks>
    public async Task<bool> SetSensitiveTextAsync(string text)
    {
        var clipboard = this.getClipboard();

        if (clipboard is null || !await TrySetTextAsync(clipboard, text))
        {
            return false;
        }

        var previousClear = this.pendingClear;
        this.pendingClear = new CancellationTokenSource();
        this.clearSecret = () => ClearAsync(clipboard, text);
        this.ScheduledClear = this.ClearLaterAsync(this.clearSecret, this.pendingClear.Token);

        if (previousClear is not null)
        {
            await previousClear.CancelAsync();
            previousClear.Dispose();
        }

        return true;
    }

    /// <summary>
    /// Clears the last secret copied at once if its scheduled clear has not finished, so a password does not
    /// outlive the application on the clipboard.
    /// </summary>
    /// <remarks>
    /// The clipboard answers at once unless another program is using it. Only then does this wait, for
    /// <see cref="ExitClearTimeout"/> at most, and it keeps running the jobs of the UI thread meanwhile,
    /// because the clipboard finishes its work there. This is the last attempt, so a failure to clear is
    /// ignored.
    /// </remarks>
    public void Dispose()
    {
        if (this.pendingClear is null)
        {
            return;
        }

        var isClearPending = this.ScheduledClear is { IsCompleted: false };

        this.pendingClear.Cancel();
        this.pendingClear.Dispose();
        this.pendingClear = null;

        if (isClearPending && this.clearSecret?.Invoke() is { IsCompleted: false } clear)
        {
            var frame = new DispatcherFrame();
            _ = clear.WaitAsync(ExitClearTimeout, this.timeProvider)
                .ContinueWith(
                    wait =>
                    {
                        _ = wait.Exception;
                        frame.Continue = false;
                    },
                    TaskScheduler.Default
                );
            Dispatcher.UIThread.PushFrame(frame);
        }
    }

    /// <summary>
    /// Clears the clipboard once the secret's lifetime has passed, if it still holds that secret, trying again
    /// every <see cref="ClearRetryInterval"/> while the clear fails.
    /// </summary>
    /// <param name="clear">Clears the secret that was copied.</param>
    /// <param name="cancellationToken">A token cancelled when another secret is copied or the application exits.</param>
    /// <returns>
    /// A task that resolves to <see langword="true"/> once the clipboard has been checked, or to
    /// <see langword="false"/> when the clear was cancelled first.
    /// </returns>
    private async Task<bool> ClearLaterAsync(Func<Task> clear, CancellationToken cancellationToken)
    {
        var delay = SensitiveTextLifetime;

        while (true)
        {
            try
            {
                await Task.Delay(delay, this.timeProvider, cancellationToken);

                await Dispatcher.UIThread.InvokeAsync(clear);

                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                delay = ClearRetryInterval;
            }
        }
    }

    /// <summary>
    /// Clears a clipboard if it still holds a secret.
    /// </summary>
    /// <param name="clipboard">The clipboard the secret was copied to.</param>
    /// <param name="text">The secret that was copied.</param>
    /// <returns>A task that completes once the clipboard has been checked.</returns>
    private static async Task ClearAsync(IClipboard clipboard, string text)
    {
        if (string.Equals(await clipboard.TryGetTextAsync(), text, StringComparison.Ordinal))
        {
            await clipboard.ClearAsync();
        }
    }

    /// <summary>
    /// Returns the clipboard of the main window, if the application has one.
    /// </summary>
    /// <returns>The clipboard, or <see langword="null"/>.</returns>
    private static IClipboard? GetMainWindowClipboard()
    {
        return
            Avalonia.Application.Current?.ApplicationLifetime
                is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow?.Clipboard
            : null;
    }
}
