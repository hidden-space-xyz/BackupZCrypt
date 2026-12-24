using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Leaves files on disk in the states only other programs or systems leave them in: under names an ordinary
/// path does not reach, or with a modification time that is no date.
/// </summary>
internal static class RawFiles
{
    /// <summary>
    /// Writes a file under exactly the given path, creating the folders above it, even where the system would
    /// drop the spaces and dots a name ends with.
    /// </summary>
    /// <param name="path">The full path of the file.</param>
    /// <param name="content">The text to write.</param>
    internal static void Write(string path, string content)
    {
        _ = Directory.CreateDirectory(Exact(Path.GetDirectoryName(path)!));
        File.WriteAllText(Exact(path), content);
    }

    /// <summary>
    /// Deletes a folder with everything in it, whatever the names are.
    /// </summary>
    /// <param name="path">The full path of the folder.</param>
    internal static void DeleteTree(string path)
    {
        Directory.Delete(Exact(path), recursive: true);
    }

    /// <summary>
    /// Gives a file a modification time past the last date the calendar has, or skips the test where the file
    /// system does not keep it.
    /// </summary>
    /// <param name="path">The file.</param>
    internal static void CorruptModificationTimeOrSkip(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only NTFS keeps a modification time that is no date.");

        using (SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite))
        {
            const long corrupt = 0x7FFF_FFFF_FFFF_FFF0;
            Assert.SkipUnless(SetFileTime(handle, 0, 0, corrupt), "The file system refused the modification time.");
        }

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => File.GetLastWriteTimeUtc(path));
    }

    private static string Exact(string path)
    {
        return OperatingSystem.IsWindows() ? @"\\?\" + path : path;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileTime(SafeFileHandle file, nint creationTime, nint lastAccessTime, in long lastWriteTime);
}
