using System.Text;

namespace BackupZCrypt.TestUtilities.FileSystem;

/// <summary>
/// A uniquely named directory under the system temp path, created on construction and deleted with
/// everything in it on dispose, so tests that run in parallel never share or leak files.
/// </summary>
public sealed class TemporaryDirectory : IDisposable
{
    private static readonly string RootPath = Path.Join(Path.GetTempPath(), "BackupZCrypt.Tests");

    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TemporaryDirectory"/> class and creates the directory.
    /// </summary>
    public TemporaryDirectory()
    {
        this.FullPath = Path.Join(RootPath, Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(this.FullPath);
    }

    /// <summary>
    /// Gets the absolute path of the directory.
    /// </summary>
    public string FullPath { get; }

    /// <summary>
    /// Joins path segments onto the directory without touching the file system.
    /// </summary>
    /// <param name="segments">The segments to append, in order.</param>
    /// <returns>The absolute path.</returns>
    public string Combine(params string[] segments)
    {
        return Path.Join([this.FullPath, .. segments]);
    }

    /// <summary>
    /// Creates a directory, and any missing parents, inside this directory.
    /// </summary>
    /// <param name="relativePath">The path relative to <see cref="FullPath"/>.</param>
    /// <returns>The absolute path of the created directory.</returns>
    public string CreateDirectory(string relativePath)
    {
        var path = this.Combine(relativePath);
        _ = Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Writes bytes to a file inside this directory, creating missing parent directories first.
    /// </summary>
    /// <param name="relativePath">The path relative to <see cref="FullPath"/>.</param>
    /// <param name="content">The bytes to write.</param>
    /// <returns>The absolute path of the written file.</returns>
    public string WriteFile(string relativePath, ReadOnlySpan<byte> content)
    {
        var path = this.Combine(relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>
    /// Writes text as UTF-8 without a byte order mark to a file inside this directory.
    /// </summary>
    /// <param name="relativePath">The path relative to <see cref="FullPath"/>.</param>
    /// <param name="content">The text to write.</param>
    /// <returns>The absolute path of the written file.</returns>
    public string WriteText(string relativePath, string content)
    {
        return this.WriteFile(relativePath, new UTF8Encoding(false).GetBytes(content));
    }

    /// <summary>
    /// Deletes the directory and everything below it, clearing read-only attributes first and retrying
    /// briefly when another process, such as an antivirus scanner, still holds a file open. A directory that
    /// still cannot be deleted is left behind rather than failing the test.
    /// </summary>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(this.FullPath))
                {
                    ClearReadOnlyAttributes(this.FullPath);
                    Directory.Delete(this.FullPath, recursive: true);
                }

                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(25 * attempt);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private static void ClearReadOnlyAttributes(string path)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };

        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                entry.Attributes &= ~FileAttributes.ReadOnly;
            }
        }
    }
}
