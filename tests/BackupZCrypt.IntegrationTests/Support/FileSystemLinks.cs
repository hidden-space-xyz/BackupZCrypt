using System.Diagnostics;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Creates the links a test needs with what the current user is allowed to create: a symbolic link
/// where the system grants that right, or a directory junction on Windows, which needs no privilege.
/// A test the system cannot support is skipped rather than failed.
/// </summary>
internal static class FileSystemLinks
{
    internal static void CreateDirectoryLinkOrSkip(string linkPath, string targetPath)
    {
        try
        {
            _ = Directory.CreateSymbolicLink(linkPath, targetPath);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (OperatingSystem.IsWindows() && TryCreateJunction(linkPath, targetPath))
            {
                return;
            }
        }

        Assert.Skip("The current user cannot create a symbolic link or a junction on this system.");
    }

    internal static void CreateFileLinkOrSkip(string linkPath, string targetPath)
    {
        try
        {
            _ = File.CreateSymbolicLink(linkPath, targetPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("The current user cannot create a file symbolic link on this system.");
        }
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(linkPath);
        startInfo.ArgumentList.Add(targetPath);

        using var process = Process.Start(startInfo);

        if (process is null)
        {
            return false;
        }

        _ = process.StandardOutput.ReadToEnd();
        _ = process.StandardError.ReadToEnd();

        return process.WaitForExit(TimeSpan.FromSeconds(10))
            && process.ExitCode is 0
            && Directory.Exists(linkPath)
            && File.GetAttributes(linkPath).HasFlag(FileAttributes.ReparsePoint);
    }
}
