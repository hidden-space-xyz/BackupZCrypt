using BackupZCrypt.Application.Engine;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for what an update and the progress totals derive from a <see cref="SourceSnapshot"/>:
/// the total listed size, and the folder list an update records, which must drop every folder that
/// now holds a file however many folders and files there are.
/// </summary>
public sealed class SourceSnapshotTests
{
    [Fact]
    internal void TotalLength_AddsTheListedSizesAndSaturatesInsteadOfWrapping()
    {
        Assert.Multiple(
            () => Assert.Equal(7, Snapshot([], ("a", 3), ("b", 4)).TotalLength),
            () => Assert.Equal(3, Snapshot([], ("a", 3), ("b", -4)).TotalLength),
            () => Assert.Equal(long.MaxValue, Snapshot([], ("a", long.MaxValue - 1), ("b", 5)).TotalLength)
        );
    }

    [Fact]
    internal void MergeDirectories_DropsEveryFolderThatNowHoldsAFileAtAnyDepth()
    {
        var snapshot = Snapshot(["docs", "docs/old", "empty", "media/raw", "mediaX"]);

        var merged = BackupWriter.MergeDirectories(
            snapshot,
            null,
            [Entry("docs/old/notes.txt"), Entry("media/raw/2024/photo.jpg"), Entry("top.txt")]
        );

        Assert.Equal(["empty", "mediaX"], merged);
    }

    [Fact]
    internal void MergeDirectories_KeepsRecordedFoldersOnlyBelowAFolderThatCouldNotBeRead()
    {
        var snapshot = Snapshot(["new"]) with { InaccessibleDirectories = ["locked"] };

        var merged = BackupWriter.MergeDirectories(snapshot, ["locked/kept", "gone"], []);

        Assert.Equal(["locked/kept", "new"], merged);
    }

    [Fact]
    internal void MergeDirectories_NoFolders_IsEmptyWithoutLookingAtTheEntries()
    {
        Assert.Empty(BackupWriter.MergeDirectories(Snapshot([]), [], null!));
    }

    [Fact]
    internal void MergeDirectories_ThousandsOfEmptyFoldersAndFiles_StaysLinear()
    {
        var folders = Enumerable.Range(0, 5_000).Select(static index => $"empty/folder-{index}").ToArray();
        var entries = Enumerable.Range(0, 100_000).Select(static index => Entry($"src/module-{index % 500}/file-{index}.txt")).ToArray();
        var started = System.Diagnostics.Stopwatch.StartNew();

        var merged = BackupWriter.MergeDirectories(Snapshot(folders), null, entries);

        Assert.Multiple(
            () => Assert.Equal(folders.Length, merged.Count),
            () => Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"Merging took {started.Elapsed}.")
        );
    }

    /// <summary>
    /// Builds a snapshot holding the given empty folders and listed files.
    /// </summary>
    /// <param name="emptyDirectories">The canonical paths of the empty folders.</param>
    /// <param name="files">The relative paths and listed sizes of the files.</param>
    /// <returns>The snapshot.</returns>
    private static SourceSnapshot Snapshot(string[] emptyDirectories, params (string Path, long Length)[] files)
    {
        return new SourceSnapshot(
            [.. files.Select(static file => new SourceFile(file.Path, file.Path, file.Path, file.Length))],
            emptyDirectories,
            [],
            [],
            [],
            [],
            []
        );
    }

    /// <summary>
    /// Builds a file entry with no chunks at the given path.
    /// </summary>
    /// <param name="path">The canonical manifest path.</param>
    /// <returns>The entry.</returns>
    private static BackupZCrypt.Domain.Archive.ChunkManifestFileEntry Entry(string path)
    {
        return new BackupZCrypt.Domain.Archive.ChunkManifestFileEntry(path, [], DateTime.UnixEpoch);
    }
}
