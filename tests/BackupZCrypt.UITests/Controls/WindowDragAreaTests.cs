using Avalonia;

using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Controls;

/// <summary>
/// Tests the drag surface that covers the title bar under in-window overlays.
/// </summary>
/// <param name="session">The headless session the surface is shown in.</param>
public sealed class WindowDragAreaTests(HeadlessSession session)
{
    [Fact]
    internal async Task AreaIsStyledAsABorder()
    {
        var (cornerRadius, padding) = await session.RunAsync(() =>
        {
            var area = new WindowDragArea { Classes = { "notice" } };
            using var host = TestWindow.Show(area, 300, 200);

            return (area.CornerRadius, area.Padding);
        });

        Assert.Equal(new CornerRadius(6), cornerRadius);
        Assert.Equal(new Thickness(12, 10), padding);
    }
}
