namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Sets and reads the Unix permission bits of files and folders in the tests that skip themselves on
/// Windows, which has none.
/// </summary>
internal static class UnixPermissions
{
    internal const UnixFileMode OwnerOnlyFolder = (UnixFileMode)0b111_000_000;

    internal const UnixFileMode SharedFolder = (UnixFileMode)0b111_101_101;

    internal const UnixFileMode SharedFile = (UnixFileMode)0b110_100_100;

    internal static void SkipOnWindows()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix permission bits.");
    }

    internal static UnixFileMode Of(string path)
    {
        return OperatingSystem.IsWindows()
            ? throw new PlatformNotSupportedException("Windows has no Unix permission bits.")
            : File.GetUnixFileMode(path);
    }

    internal static void Set(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows has no Unix permission bits.");
        }

        File.SetUnixFileMode(path, mode);
    }
}
