using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Makes a directory unreadable to the current user for the length of a test: a deny rule on Windows,
/// no permissions on other systems. A test is skipped when the user can read the folder anyway, as an
/// administrator or root can.
/// </summary>
internal static class DirectoryAccess
{
    internal static IDisposable DenyListingOrSkip(string directoryPath)
    {
        var restore = OperatingSystem.IsWindows() ? DenyOnWindows(directoryPath) : DenyOnUnix(directoryPath);

        if (CanList(directoryPath))
        {
            restore.Dispose();
            Assert.Skip("The current user can list a folder it has been denied, as an administrator or root can.");
        }

        return restore;
    }

    private static bool CanList(string directoryPath)
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(directoryPath).Any();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static Restorer DenyOnWindows(string directoryPath)
    {
        var directory = new DirectoryInfo(directoryPath);
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The current user has no security identifier.");
        var rule = new FileSystemAccessRule(user, FileSystemRights.ListDirectory, AccessControlType.Deny);

        var security = directory.GetAccessControl();
        security.AddAccessRule(rule);
        directory.SetAccessControl(security);

        return new Restorer(() =>
        {
            var current = directory.GetAccessControl();
            _ = current.RemoveAccessRule(rule);
            directory.SetAccessControl(current);
        });
    }

    [UnsupportedOSPlatform("windows")]
    private static Restorer DenyOnUnix(string directoryPath)
    {
        var mode = File.GetUnixFileMode(directoryPath);
        File.SetUnixFileMode(directoryPath, UnixFileMode.None);

        return new Restorer(() => File.SetUnixFileMode(directoryPath, mode));
    }

    /// <summary>
    /// Gives the directory its access back the first time it is disposed.
    /// </summary>
    /// <param name="restore">Undoes the denial.</param>
    private sealed class Restorer(Action restore) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref this.disposed, 1) is 0)
            {
                restore();
            }
        }
    }
}
