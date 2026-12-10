using BackupZCrypt.Application.Settings;

namespace BackupZCrypt.UnitTests.Application.Settings;

/// <summary>
/// Tests for the settings types that implement <see cref="ISettings{TSelf}"/>.
/// </summary>
public sealed class ISettingsTests
{
    [Fact]
    internal void EverySettingsTypeIsStoredInAFileOfItsOwn()
    {
        string[] names = [BackupCreationSettings.FileName, LanguageSettings.FileName, RecentPathSettings.FileName];

        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, static name => Assert.EndsWith(".json", name, StringComparison.Ordinal));
        Assert.All(names, static name => Assert.Equal(Path.GetFileName(name), name));
    }

    [Fact]
    internal void TheDefaultsHoldNoLanguageAndNoRecentPaths()
    {
        Assert.Equal(new LanguageSettings(null), LanguageSettings.DefaultValue);
        Assert.Equal(new RecentPathSettings(null, null), RecentPathSettings.DefaultValue);
    }
}
