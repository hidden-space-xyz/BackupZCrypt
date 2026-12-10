using System.Reflection;

using Avalonia;
using Avalonia.Media;

using BackupZCrypt.Desktop.Assets;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Assets;

/// <summary>
/// Tests that every icon geometry parses and that every point it is drawn through lies on the 24x24 grid the icon
/// controls are sized for.
/// </summary>
/// <param name="session">The headless session the geometries are created in.</param>
public sealed class IconsTests(HeadlessSession session)
{
    private const double GridSize = 24;

    /// <summary>
    /// Gets the name of every icon the application draws.
    /// </summary>
    public static TheoryData<string> EveryIcon =>
    [
        .. typeof(Icons)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(property => property.PropertyType == typeof(StreamGeometry))
            .Select(property => property.Name),
    ];

    [Theory]
    [MemberData(nameof(EveryIcon))]
    internal async Task IconParsesIntoAShapeInsideTheGrid(string name)
    {
        var bounds = await session.RunAsync(() =>
        {
            var geometry = (StreamGeometry?)typeof(Icons).GetProperty(name)!.GetValue(null);
            Assert.NotNull(geometry);
            return geometry.Bounds;
        });

        Assert.True(bounds.Width > GridSize / 2, $"{name} spans too little of the grid: {bounds}.");
        Assert.True(new Rect(0, 0, GridSize, GridSize).Contains(bounds), $"{name} leaves the {GridSize}x{GridSize} grid: {bounds}.");
    }
}
