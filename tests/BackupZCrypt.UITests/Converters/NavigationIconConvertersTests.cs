using System.Globalization;

using Avalonia;
using Avalonia.Media;

using BackupZCrypt.Desktop.Assets;
using BackupZCrypt.Desktop.Converters;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Converters;

/// <summary>
/// Tests the converter that draws the sidebar icon each navigation entry names.
/// </summary>
/// <param name="session">The headless session the geometries are created in.</param>
public sealed class NavigationIconConvertersTests(HeadlessSession session)
{
    private static readonly Dictionary<NavigationIcon, string> ExpectedIcons = new()
    {
        [NavigationIcon.CreateBackup] = nameof(Icons.ShieldLock),
        [NavigationIcon.UpdateBackup] = nameof(Icons.ArrowSync),
        [NavigationIcon.RestoreBackup] = nameof(Icons.BoxArrowDown),
        [NavigationIcon.VerifyBackup] = nameof(Icons.ShieldCheck),
        [NavigationIcon.Settings] = nameof(Icons.Settings),
        [NavigationIcon.About] = nameof(Icons.Info),
    };

    /// <summary>
    /// Gets every navigation icon the view models can name.
    /// </summary>
    public static TheoryData<string> EveryIcon => [.. Enum.GetNames<NavigationIcon>()];

    [Theory]
    [MemberData(nameof(EveryIcon))]
    internal async Task ToGeometryDrawsTheIconOfEachEntry(string iconName)
    {
        var icon = Enum.Parse<NavigationIcon>(iconName);
        Assert.True(ExpectedIcons.TryGetValue(icon, out var expectedIcon), $"No expected geometry is listed for {icon}.");

        var (actual, expected) = await session.RunAsync(() =>
            (
                NavigationIconConverters.ToGeometry.Convert(icon, typeof(StreamGeometry), null, CultureInfo.InvariantCulture),
                typeof(Icons).GetProperty(expectedIcon)!.GetValue(null)
            )
        );

        Assert.NotNull(expected);
        Assert.Same(expected, actual);
    }

    [Fact]
    internal async Task ToGeometryRefusesAValueThatNamesNoIcon()
    {
        var exception = await session.RunAsync(() =>
            Record.Exception(() =>
                NavigationIconConverters.ToGeometry.Convert((NavigationIcon)99, typeof(StreamGeometry), null, CultureInfo.InvariantCulture)
            )
        );

        Assert.Equal("icon", Assert.IsType<ArgumentOutOfRangeException>(exception).ParamName);
    }

    [Fact]
    internal async Task ToGeometryLeavesAnythingButAnIconUnset()
    {
        var result = await session.RunAsync(() =>
            NavigationIconConverters.ToGeometry.Convert("CreateBackup", typeof(StreamGeometry), null, CultureInfo.InvariantCulture)
        );

        Assert.Same(AvaloniaProperty.UnsetValue, result);
    }
}
