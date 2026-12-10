using Avalonia;
using Avalonia.Headless;

using BackupZCrypt.Desktop;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// The entry point of the headless session: the real <see cref="App"/>, with its XAML styles and
/// resources, on the headless platform. No desktop lifetime exists, so the application does not build
/// its service container or show its main window; each test builds the window it needs.
/// </summary>
public static class HeadlessApp
{
    /// <summary>
    /// Builds the application on the headless platform.
    /// </summary>
    /// <returns>The configured builder.</returns>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
