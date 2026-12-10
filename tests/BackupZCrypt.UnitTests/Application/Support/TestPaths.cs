namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// Fully qualified paths on the running system for tests whose file system is faked, so nothing is read
/// or written at them.
/// </summary>
internal static class TestPaths
{
    public static readonly string Root = InMemoryFileSystem.Normalize(
        Path.Join(Path.GetTempPath(), "BackupZCrypt.UnitTests.Virtual")
    );

    public static readonly string SystemRoot = Path.GetPathRoot(Root)!;

    public static string Combine(params string[] segments)
    {
        return Path.Join([Root, .. segments]);
    }
}
