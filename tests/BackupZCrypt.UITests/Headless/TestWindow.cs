using Avalonia.Controls;
using Avalonia.Threading;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// A window shown on the headless platform for the length of a test, closed again when disposed so no test
/// leaves a window, its focus, or its overlays behind for the next one.
/// </summary>
internal sealed class TestWindow : IDisposable
{
    private TestWindow(Window window)
    {
        this.Window = window;
    }

    public Window Window { get; }

    public static TestWindow Show(Control content, double width = 1120, double height = 760)
    {
        return Show(new Window { Width = width, Height = height, Content = content });
    }

    public static TestWindow Show(Window window)
    {
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new TestWindow(window);
    }

    public void Dispose()
    {
        this.Window.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
