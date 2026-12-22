using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// Asks a window to close the way the operating system does when the user clicks its close button or presses
/// Alt+F4: through the platform window's closing callback, which reports a close that is not programmatic. The
/// callback is public on the platform interface but hidden from the reference assemblies, so it is read through
/// reflection.
/// </summary>
internal static class UserClose
{
    public static bool IsRefused(Window window, WindowCloseReason reason = WindowCloseReason.WindowClosing)
    {
        var platformWindow = Assert.IsType<IWindowImpl>(window.PlatformImpl, exactMatch: false);
        var closing = typeof(IWindowImpl).GetProperty("Closing")?.GetValue(platformWindow);
        var callback = Assert.IsType<Func<WindowCloseReason, bool>>(closing);

        var refused = callback(reason);
        Dispatcher.UIThread.RunJobs();
        return refused;
    }
}
