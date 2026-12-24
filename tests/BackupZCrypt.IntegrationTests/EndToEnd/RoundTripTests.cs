using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Creates archives through the application's real service graph on the real file system and restores
/// them, checking that every byte, name, and folder of the source comes back.
/// </summary>
public sealed class RoundTripTests
{
    /// <summary>
    /// Gets every combination of cipher, key derivation function, and compression mode a user can choose.
    /// </summary>
    public static TheoryData<EncryptionAlgorithm, KeyDerivationAlgorithm, CompressionMode> AlgorithmCombinations
    {
        get
        {
            TheoryData<EncryptionAlgorithm, KeyDerivationAlgorithm, CompressionMode> combinations = [];

            foreach (var encryption in Enum.GetValues<EncryptionAlgorithm>())
            {
                foreach (var keyDerivation in Enum.GetValues<KeyDerivationAlgorithm>())
                {
                    foreach (var compression in Enum.GetValues<CompressionMode>())
                    {
                        combinations.Add(encryption, keyDerivation, compression);
                    }
                }
            }

            return combinations;
        }
    }

    [Theory]
    [MemberData(nameof(AlgorithmCombinations))]
    internal async Task EveryAlgorithmCombinationRestoresTheSourceExactly(
        EncryptionAlgorithm encryption,
        KeyDerivationAlgorithm keyDerivation,
        CompressionMode compression
    )
    {
        using var workspace = new BackupWorkspace();
        var (files, bytes) = SourceTrees.WriteMixed(workspace);

        var created = (await workspace.CreateAsync(workspace.CreateRequest(encryption, keyDerivation, compression))).Completed();
        var restored = (await workspace.RestoreAsync()).Completed();
        var verified = (await workspace.VerifyAsync()).Completed();
        var manifest = await workspace.ReadManifestAsync();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => AssertCompleted(created, files, bytes),
            () => AssertCompleted(restored, files, bytes),
            () => AssertCompleted(verified, files, bytes),
            () => Assert.Equal(
                new ManifestHeader(encryption, keyDerivation, KeyDerivationPolicy.GetDefault(keyDerivation), compression),
                manifest.Header
            ),
            () => Assert.Equal(["docs/branch/leaf", "empty-dir"], manifest.Directories),
            () => Assert.All(
                manifest.Files,
                file => Assert.All(file.Chunks, chunk => Assert.Equal(IsCompressed(compression, file.OriginalPath), chunk.Compressed))
            )
        );
    }

    [Fact]
    internal async Task FileLargerThanTheLargestChunkIsSplitAndRestoredWhole()
    {
        using var workspace = new BackupWorkspace();
        var content = DeterministicData.RandomBytes(BackupConstants.MaximumChunkSize + (64 * 1024), 11);
        _ = workspace.WriteSource("large.bin", content);

        var created = (await workspace.CreateAsync()).Completed();
        var restored = (await workspace.RestoreAsync()).Completed();
        var entry = Assert.Single((await workspace.ReadManifestAsync()).Files);

        Assert.Multiple(
            () => AssertCompleted(created, 1, content.Length),
            () => AssertCompleted(restored, 1, content.Length),
            () => Assert.True(entry.Chunks.Count >= 2, $"Expected several chunks, found {entry.Chunks.Count}."),
            () => Assert.All(entry.Chunks, chunk => Assert.InRange(chunk.Size, 1, BackupConstants.MaximumChunkSize)),
            () => Assert.Equal(content, File.ReadAllBytes(Path.Join(workspace.RestorePath, "large.bin")))
        );
    }

    [Fact]
    internal async Task ManySmallFilesArePackedIntoOnePackAndRestored()
    {
        using var workspace = new BackupWorkspace();

        for (var index = 0; index < 300; index++)
        {
            _ = workspace.WriteSource($"small/file{index:D3}.txt", DeterministicData.CompressibleBytes(100 + index, index));
        }

        _ = (await workspace.CreateAsync()).Completed();
        var restored = (await workspace.RestoreAsync()).Completed();
        var manifest = await workspace.ReadManifestAsync();
        var pack = Assert.Single(workspace.PackFiles());

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(300, restored.ProcessedFiles),
            () => Assert.Equal(300, manifest.Files.Count),
            () => Assert.All(
                manifest.Files,
                file => Assert.Equal(Path.GetFileNameWithoutExtension(pack), Assert.Single(file.Chunks).Pack)
            )
        );
    }

    [Fact]
    internal async Task DeeplyNestedFileIsRestoredAtTheSameDepth()
    {
        using var workspace = new BackupWorkspace();
        var relative = string.Join('/', Enumerable.Range(0, 25).Select(static level => $"d{level:D2}")) + "/leaf.txt";
        _ = workspace.WriteSource(relative, DeterministicData.CompressibleBytes(2_000, 12));

        _ = (await workspace.CreateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Equal(relative, Assert.Single((await workspace.ReadManifestAsync()).Files).OriginalPath);
    }

    [Fact]
    internal async Task RestoreIntoADestinationTypedWithATrailingSeparatorRestoresEveryFile()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("top.txt", DeterministicData.CompressibleBytes(1_000, 13));
        _ = workspace.WriteSource("sub/nested.txt", DeterministicData.CompressibleBytes(1_000, 14));
        _ = (await workspace.CreateAsync()).Completed();

        var restored = (
            await workspace.RestoreAsync(workspace.RestoreRequest(workspace.RestorePath + Path.DirectorySeparatorChar))
        ).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Empty(restored.Errors),
            () => Assert.Equal(2, restored.ProcessedFiles)
        );
    }

    [Fact]
    internal async Task IdenticalFilesAreStoredOnceAndAllRestored()
    {
        using var workspace = new BackupWorkspace();
        var content = DeterministicData.RandomBytes(300_000, 13);
        _ = workspace.WriteSource("a.bin", content);
        _ = workspace.WriteSource("nested/b.bin", content);
        _ = workspace.WriteSource("nested/deeper/c.bin", content);

        var created = (await workspace.CreateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();
        var manifest = await workspace.ReadManifestAsync();
        var storedBytes = workspace.PackFiles().Sum(static pack => new FileInfo(pack).Length);

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(3L * content.Length, created.TotalBytes),
            () => Assert.All(manifest.Files, file => Assert.Equal(manifest.Files[0].Chunks, file.Chunks)),
            () => Assert.InRange(storedBytes, content.Length, 2L * content.Length)
        );
    }

    [Fact]
    internal async Task ContentSharedByAFileThatIsCompressedAndOneThatIsNotRestoresInBoth()
    {
        using var workspace = new BackupWorkspace();
        var content = DeterministicData.CompressibleBytes(60_000, 14);
        _ = workspace.WriteSource("text.txt", content);
        _ = workspace.WriteSource("image.jpg", content);

        _ = (await workspace.CreateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();
        var manifest = await workspace.ReadManifestAsync();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Single(manifest.Files.SelectMany(static file => file.Chunks).Distinct());
    }

    [Fact]
    internal async Task SourceOfOnlyEmptyFilesAndFoldersRoundTripsWithoutAnyPack()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("empty.txt", []);
        _ = workspace.WriteSource("folder/also-empty.dat", []);
        _ = workspace.CreateSourceDirectory("folder/nothing-here");

        var created = (await workspace.CreateAsync()).Completed();
        var restored = (await workspace.RestoreAsync()).Completed();
        var verified = (await workspace.VerifyAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => AssertCompleted(created, 2, 0),
            () => AssertCompleted(restored, 2, 0),
            () => AssertCompleted(verified, 2, 0),
            () => Assert.Empty(workspace.PackFiles())
        );
    }

    [Fact]
    internal async Task SourceLargerThanOnePackIsSpreadOverSeveralPacksAndRestored()
    {
        using var workspace = new BackupWorkspace();

        for (var index = 0; index < 5; index++)
        {
            _ = workspace.WriteSource($"part{index}.bin", DeterministicData.RandomBytes((7 * 1024 * 1024) / 2, 100 + index));
        }

        var created = (await workspace.CreateAsync(workspace.CreateRequest(compression: CompressionMode.None))).Completed();
        _ = (await workspace.RestoreAsync()).Completed();
        var verified = (await workspace.VerifyAsync()).Completed();
        var packs = workspace.PackFiles();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(5, created.ProcessedFiles),
            () => Assert.Equal(5, verified.ProcessedFiles),
            () => Assert.Equal(2, packs.Length),
            () => Assert.All(packs, pack => Assert.InRange(new FileInfo(pack).Length, 1, BackupConstants.MaximumPackSize))
        );
    }

    [Fact]
    internal async Task CreatingOverAnExistingBackupAsksFirstThenReplacesItAndPrunesItsPacks()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("first.txt", DeterministicData.CompressibleBytes(5_000, 15));
        _ = (await workspace.CreateAsync()).Completed();
        var oldPacks = workspace.PackFiles();
        var oldBackup = workspace.BackupSnapshot();

        File.Delete(workspace.SourceFile("first.txt"));
        _ = workspace.WriteSource("second.txt", DeterministicData.CompressibleBytes(6_000, 16));

        var pending = (await workspace.CreateAsync()).PendingWarnings();
        DirectorySnapshot.AssertEquivalent(oldBackup, workspace.BackupSnapshot());

        _ = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(["DestinationContainsBackup"], pending),
            () => Assert.Single(workspace.PackFiles()),
            () => Assert.Empty(workspace.PackFiles().Intersect(oldPacks))
        );
    }

    [Fact]
    internal async Task CreatingOverPacksLeftWithoutAManifestAsksFirstThenDeletesThem()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("first.txt", DeterministicData.CompressibleBytes(5_000, 24));
        _ = (await workspace.CreateAsync()).Completed();
        var oldPacks = workspace.PackFiles();
        File.Delete(workspace.ManifestPath);
        var remains = workspace.BackupSnapshot();

        var pending = (await workspace.CreateAsync()).PendingWarnings();
        DirectorySnapshot.AssertEquivalent(remains, workspace.BackupSnapshot());

        _ = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();

        Assert.Multiple(
            () => Assert.Equal(["DestinationContainsBackup"], pending),
            () => Assert.Single(workspace.PackFiles()),
            () => Assert.Empty(workspace.PackFiles().Intersect(oldPacks))
        );
    }

    [Fact]
    internal async Task RestoreReappliesModificationTimesAndTheReadOnlyFlag()
    {
        using var workspace = new BackupWorkspace();
        var modified = new DateTime(2001, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc);
        var plain = workspace.WriteSource("plain.txt", DeterministicData.CompressibleBytes(1_000, 17));
        var locked = workspace.WriteSource("folder/locked.txt", DeterministicData.CompressibleBytes(1_000, 18));
        var empty = workspace.WriteSource("empty.txt", []);
        File.SetLastWriteTimeUtc(plain, modified);
        File.SetLastWriteTimeUtc(locked, modified.AddDays(1));
        File.SetLastWriteTimeUtc(empty, modified.AddDays(2));
        File.SetAttributes(locked, File.GetAttributes(locked) | FileAttributes.ReadOnly);

        _ = (await workspace.CreateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        var restoredLocked = Path.Join(workspace.RestorePath, "folder", "locked.txt");
        Assert.Multiple(
            () => Assert.Equal(modified, File.GetLastWriteTimeUtc(Path.Join(workspace.RestorePath, "plain.txt"))),
            () => Assert.Equal(modified.AddDays(1), File.GetLastWriteTimeUtc(restoredLocked)),
            () => Assert.Equal(modified.AddDays(2), File.GetLastWriteTimeUtc(Path.Join(workspace.RestorePath, "empty.txt"))),
            () => Assert.True(File.GetAttributes(restoredLocked).HasFlag(FileAttributes.ReadOnly)),
            () => Assert.False(File.GetAttributes(Path.Join(workspace.RestorePath, "plain.txt")).HasFlag(FileAttributes.ReadOnly))
        );
    }

    [Fact]
    internal async Task RestoreReappliesTheHiddenFlagOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows records a hidden flag.");

        using var workspace = new BackupWorkspace();
        var hidden = workspace.WriteSource("hidden.txt", DeterministicData.CompressibleBytes(500, 19));
        _ = workspace.WriteSource("visible.txt", DeterministicData.CompressibleBytes(500, 20));
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);

        _ = (await workspace.CreateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.True(File.GetAttributes(Path.Join(workspace.RestorePath, "hidden.txt")).HasFlag(FileAttributes.Hidden)),
            () => Assert.False(File.GetAttributes(Path.Join(workspace.RestorePath, "visible.txt")).HasFlag(FileAttributes.Hidden))
        );
    }

    private static void AssertCompleted(BackupResult result, int files, long bytes)
    {
        Assert.Multiple(
            () => Assert.Equal(files, result.TotalFiles),
            () => Assert.Equal(files, result.ProcessedFiles),
            () => Assert.Equal(bytes, result.TotalBytes),
            () => Assert.Empty(result.Errors),
            () => Assert.Empty(result.Warnings),
            () => Assert.Null(result.Update)
        );
    }

    private static bool IsCompressed(CompressionMode mode, string path)
    {
        return mode switch
        {
            CompressionMode.None => false,
            CompressionMode.Full => true,
            _ => !SourceTrees.PrecompressedFiles.Contains(path),
        };
    }
}
