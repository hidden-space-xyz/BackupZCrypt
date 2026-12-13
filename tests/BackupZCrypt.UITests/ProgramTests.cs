using BackupZCrypt.Desktop;

namespace BackupZCrypt.UITests;

/// <summary>
/// Tests the application builder the process entry point and the visual designer start the application from.
/// </summary>
public sealed class ProgramTests
{
    [Fact]
    internal void BuildAvaloniaAppTargetsTheApplicationOnTheDetectedPlatformWithoutStartingIt()
    {
        var builder = Program.BuildAvaloniaApp();

        Assert.Equal(typeof(App), builder.ApplicationType);
        Assert.NotNull(builder.WindowingSubsystemInitializer);
        Assert.Equal("Skia", builder.RenderingSubsystemName);
        Assert.Null(builder.Instance);
    }
}
