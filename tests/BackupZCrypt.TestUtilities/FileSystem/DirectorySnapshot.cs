using System.Security.Cryptography;

using Xunit;

namespace BackupZCrypt.TestUtilities.FileSystem;

/// <summary>
/// The content of a directory tree at one moment: every file's relative path mapped to the SHA-256 of
/// its bytes, and every subdirectory's relative path, both with <c>/</c> separators and in ordinal order,
/// so two trees can be compared with plain equality regardless of the operating system.
/// </summary>
public sealed class DirectorySnapshot
{
    private DirectorySnapshot(SortedDictionary<string, string> files, List<string> directories)
    {
        this.Files = files;
        this.Directories = directories;
    }

    /// <summary>
    /// Gets each file's relative path mapped to the lowercase hexadecimal SHA-256 of its content.
    /// </summary>
    public IReadOnlyDictionary<string, string> Files { get; }

    /// <summary>
    /// Gets the relative path of every subdirectory, empty ones included.
    /// </summary>
    public IReadOnlyList<string> Directories { get; }

    /// <summary>
    /// Reads a directory tree. Reparse points, such as symbolic links and junctions, are left out.
    /// </summary>
    /// <param name="rootPath">The directory to read.</param>
    /// <returns>The snapshot.</returns>
    public static DirectorySnapshot Capture(string rootPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootPath);

        var root = new DirectoryInfo(rootPath);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var directories = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        foreach (var entry in root.EnumerateFileSystemInfos("*", options))
        {
            var relative = Path.GetRelativePath(root.FullName, entry.FullName).Replace('\\', '/');

            if (entry is DirectoryInfo)
            {
                directories.Add(relative);
            }
            else
            {
                using var stream = File.OpenRead(entry.FullName);
                files[relative] = Convert.ToHexStringLower(SHA256.HashData(stream));
            }
        }

        directories.Sort(StringComparer.Ordinal);
        return new DirectorySnapshot(files, directories);
    }

    /// <summary>
    /// Asserts that two snapshots hold the same files with the same content and the same directories,
    /// naming every missing, unexpected, and changed path when they differ.
    /// </summary>
    /// <param name="expected">The expected tree.</param>
    /// <param name="actual">The actual tree.</param>
    public static void AssertEquivalent(DirectorySnapshot expected, DirectorySnapshot actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        var missing = expected.Files.Keys.Except(actual.Files.Keys, StringComparer.Ordinal).ToList();
        var unexpected = actual.Files.Keys.Except(expected.Files.Keys, StringComparer.Ordinal).ToList();
        var changed = expected
            .Files.Where(pair =>
                actual.Files.TryGetValue(pair.Key, out var hash) && !string.Equals(hash, pair.Value, StringComparison.Ordinal)
            )
            .Select(pair => pair.Key)
            .ToList();

        Assert.Multiple(
            () => Assert.True(missing.Count == 0, "Missing files: " + string.Join(", ", missing)),
            () => Assert.True(unexpected.Count == 0, "Unexpected files: " + string.Join(", ", unexpected)),
            () => Assert.True(changed.Count == 0, "Files with different content: " + string.Join(", ", changed)),
            () => Assert.Equal(expected.Directories, actual.Directories)
        );
    }
}
