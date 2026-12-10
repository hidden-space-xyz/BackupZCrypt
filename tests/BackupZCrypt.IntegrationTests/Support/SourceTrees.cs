using BackupZCrypt.TestUtilities.Data;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Source folders the end-to-end tests back up, written into a workspace's source folder.
/// </summary>
internal static class SourceTrees
{
    internal static readonly string[] PrecompressedFiles = ["photo.jpg", "bundle.tar.gz"];

    /// <summary>
    /// Writes a folder that mixes the shapes a backup must keep: text that compresses, files whose
    /// extension marks them as already compressed, random data, empty files, empty folders, deep
    /// nesting, two files with the same content, and names with accents, spaces, CJK characters, and
    /// an emoji.
    /// </summary>
    /// <param name="workspace">The workspace whose source folder is written.</param>
    /// <returns>The number of files written and their total size.</returns>
    internal static (int Files, long Bytes) WriteMixed(BackupWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        (string Path, byte[] Content)[] files =
        [
            ("readme.txt", DeterministicData.CompressibleBytes(24_000, 1)),
            ("photo.jpg", DeterministicData.RandomBytes(16_000, 2)),
            ("bundle.tar.gz", DeterministicData.RandomBytes(5_000, 3)),
            ("docs/notes.md", DeterministicData.CompressibleBytes(6_000, 4)),
            ("docs/nested/deep/data.bin", DeterministicData.RandomBytes(9_000, 5)),
            ("empty.txt", []),
            ("docs/empty.log", []),
            ("copies/first.dat", DeterministicData.RandomBytes(20_000, 6)),
            ("copies/second.dat", DeterministicData.RandomBytes(20_000, 6)),
            ("names/café ñandú.txt", DeterministicData.CompressibleBytes(500, 7)),
            ("names/spaced folder/日本語 ファイル.txt", DeterministicData.CompressibleBytes(700, 8)),
            ("names/emoji 😀.txt", DeterministicData.CompressibleBytes(300, 9)),
        ];

        foreach (var (path, content) in files)
        {
            _ = workspace.WriteSource(path, content);
        }

        _ = workspace.CreateSourceDirectory("empty-dir");
        _ = workspace.CreateSourceDirectory("docs/branch/leaf");

        return (files.Length, files.Sum(static file => (long)file.Content.Length));
    }
}
