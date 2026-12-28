using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="BackupRestorer"/> run in memory, where the backup can be damaged and any step of
/// a restore or verify can be made to fail.
/// </summary>
public sealed class BackupRestorerTests
{
    private static readonly DateTime Recorded = new(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private static readonly (string Path, byte[] Content)[] SmallFiles =
    [
        .. Enumerable.Range(0, 5).Select(static index => ($"{index}.bin", DeterministicData.RandomBytes(100, 50 + index))),
    ];

    [Fact]
    internal async Task ARestoreRebuildsEveryFileAndFolderWithItsRecordedMetadata()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1, 2, 3], Recorded);
        engine.FileSystem.SetAttributes(EngineHarness.SourceFile("a.txt"), isReadOnly: true, isHidden: false, unixMode: 448);
        _ = engine.AddSourceFile("sub/b.bin", DeterministicData.RandomBytes(2500, 1));
        _ = engine.AddSourceFile("empty.txt", []);
        _ = engine.FileSystem.AddDirectory(EngineHarness.SourceFile("dirs/empty"));
        Assert.True((await engine.CreateAsync()).IsSuccess);
        var progress = new RecordingProgress<BackupStatus>();

        var result = await engine.RestoreAsync(progress);

        Assert.True(result.Value.IsSuccess);
        Assert.Equal(3, result.Value.ProcessedFiles);
        Assert.Equal(2503, result.Value.TotalBytes);
        Assert.Equal([1, 2, 3], engine.FileSystem.ReadFile(EngineHarness.RestoredFile("a.txt")));
        Assert.Equal(DeterministicData.RandomBytes(2500, 1), engine.FileSystem.ReadFile(EngineHarness.RestoredFile("sub/b.bin")));
        Assert.Empty(engine.FileSystem.ReadFile(EngineHarness.RestoredFile("empty.txt")));
        Assert.True(engine.FileSystem.DirectoryExists(EngineHarness.RestoredFile("dirs/empty")));
        Assert.Equal(new FileMetadata(3, Recorded, true, false, 448), engine.FileSystem.MetadataOf(EngineHarness.RestoredFile("a.txt")));
        Assert.Equal(new BackupStatus(0, 3, 0, 2503, TimeSpan.Zero), progress.Reports[0]);
        Assert.Equal(2503, progress.Reports.Max(static status => status.ProcessedBytes));
    }

    [Fact]
    internal async Task AWrongPasswordRestoresNothingAndCreatesNoFolder()
    {
        var engine = await CreatedAsync(("a.txt", [1]));

        var result = await engine.RestoreAsync(password: TestPasswords.OtherStrong);

        MessageAssert.Codes([MessageCode.InvalidPassword], result.Errors);
        Assert.False(engine.FileSystem.DirectoryExists(EngineHarness.RestorePath));
    }

    [Fact]
    internal async Task AFolderWithoutABackupCannotBeRestored()
    {
        var engine = new EngineHarness();
        _ = engine.FileSystem.AddDirectory(EngineHarness.BackupPath);

        var result = await engine.RestoreAsync();

        MessageAssert.Codes([MessageCode.ManifestRequiredForDecryption], result.Errors);
    }

    [Fact]
    internal async Task AFileWithADamagedChunkIsReportedWhileTheOthersAreRestored()
    {
        var engine = await CreatedAsync(("good.txt", [1, 2, 3]), ("bad.bin", DeterministicData.RandomBytes(100, 2)));
        await DamageChunkOfAsync(engine, "bad.bin");

        var result = await engine.RestoreAsync();

        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.Equal(2, result.Value.TotalFiles);
        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DecryptionErrorFormat,
                    "bad.bin",
                    MessageAssert.Message(MessageCode.ReasonDataCorrupted)
                ),
            ],
            result.Value.Errors
        );
        Assert.False(engine.FileSystem.FileExists(EngineHarness.RestoredFile("bad.bin")));
        Assert.True(engine.FileSystem.FileExists(EngineHarness.RestoredFile("good.txt")));
    }

    [Fact]
    internal async Task ARestoreWhereEveryFileFailsReportsThemInPathOrder()
    {
        var engine = await CreatedAsync(("b.txt", [2]), ("a.txt", [1]));
        engine.FileSystem.DeleteFile(Path.Join(EngineHarness.ChunksPath, Assert.Single(engine.PackFiles())));

        var result = await engine.RestoreAsync();

        var missing = MessageAssert.Message(MessageCode.ReasonChunkMissing);
        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.AllFilesFailed),
                MessageAssert.Message(MessageCode.DecryptionErrorFormat, "a.txt", missing),
                MessageAssert.Message(MessageCode.DecryptionErrorFormat, "b.txt", missing),
            ],
            result.Errors
        );
    }

    [Fact]
    internal async Task NothingIsRestoredIntoTheBackupFolderItself()
    {
        var engine = await CreatedAsync(["backup/empty"], ("backup/evil.txt", [6]), ("ok.txt", [7]));
        var manifest = engine.FileSystem.ReadFile(EngineHarness.ManifestPath);

        var result = await engine.Restorer.RestoreAsync(
            EngineHarness.BackupPath,
            TestPaths.Root,
            EngineHarness.Password,
            NullProgress<BackupStatus>.Instance,
            null,
            TestContext.Current.CancellationToken
        );

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.RestoreTargetInsideBackupFormat, "backup/empty"),
                MessageAssert.Message(MessageCode.RestoreTargetInsideBackupFormat, "backup/evil.txt"),
            ],
            result.Value.Errors
        );
        Assert.Equal([7], engine.FileSystem.ReadFile(Path.Join(TestPaths.Root, "ok.txt")));
        Assert.False(engine.FileSystem.FileExists(Path.Join(EngineHarness.BackupPath, "evil.txt")));
        Assert.False(engine.FileSystem.DirectoryExists(Path.Join(EngineHarness.BackupPath, "empty")));
        Assert.Equal(manifest, engine.FileSystem.ReadFile(EngineHarness.ManifestPath));
    }

    [Fact]
    internal async Task NamesThisSystemCannotCreateAreReportedInsteadOfRestored()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses these names.");
        var engine = await CreatedAsync(["con"], ("aux.txt", [1]), ("ok.txt", [2]));

        var result = await engine.RestoreAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.RestoreNameNotSupportedFormat, "aux.txt"),
                MessageAssert.Message(MessageCode.RestoreNameNotSupportedFormat, "con"),
            ],
            result.Value.Errors
        );
        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.False(engine.FileSystem.FileExists(EngineHarness.RestoredFile("aux.txt")));
    }

    [Fact]
    internal async Task APathThatGrowsTooLongForWindowsOnceRecordedIsReportedWhileTheOthersAreRestored()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows limits the length of a resolved path.");
        var planted = string.Join('/', [.. Enumerable.Repeat(new string('\uFB2C', 255), 43), "deep.txt"]);
        var recorded = ManifestPathPolicy.ToManifestPath(planted);
        Assert.InRange(planted.Length, 1, 12_000);
        Assert.InRange(recorded.Length, short.MaxValue + 1, int.MaxValue);
        var engine = await CreatedAsync((planted, [1]), ("ok.txt", [2]));

        var result = await engine.RestoreAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DecryptionErrorFormat,
                    recorded,
                    MessageAssert.Message(MessageCode.ReasonPathTooLong)
                ),
            ],
            result.Value.Errors
        );
        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.Equal(2, result.Value.TotalFiles);
        Assert.Equal([2], engine.FileSystem.ReadFile(EngineHarness.RestoredFile("ok.txt")));
    }

    [Fact]
    internal async Task NamesThatOnlyDifferInCaseClashExactlyWherePathsIgnoreCase()
    {
        var engine = await CreatedAsync(("README.txt", [1]), ("Readme.txt", [2]));

        var result = await engine.RestoreAsync();

        if (PathNormalizationHelper.PathComparer is StringComparison.OrdinalIgnoreCase)
        {
            MessageAssert.Equal(
                [MessageAssert.Message(MessageCode.RestoreNameConflictFormat, "Readme.txt", "README.txt")],
                result.Value.Errors
            );
            Assert.Equal([1], engine.FileSystem.ReadFile(EngineHarness.RestoredFile("README.txt")));
        }
        else
        {
            Assert.Empty(result.Value.Errors);
            Assert.Equal(2, result.Value.ProcessedFiles);
        }
    }

    [Fact]
    internal async Task AFolderThatCannotBeCreatedIsReportedWhileTheFilesAreRestored()
    {
        var engine = await CreatedAsync(["blocked"], ("a.txt", [1]));
        var blocked = InMemoryFileSystem.Normalize(EngineHarness.RestoredFile("blocked"));
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.CreateDirectory && path == blocked ? new UnauthorizedAccessException() : null;

        var result = await engine.RestoreAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DecryptionErrorFormat,
                    "blocked",
                    MessageAssert.Message(MessageCode.ReasonAccessDenied)
                ),
            ],
            result.Value.Errors
        );
        Assert.Equal(1, result.Value.ProcessedFiles);
    }

    [Fact]
    internal async Task EveryFolderTheRestoreCreatesIsPrivateAndAnExistingOneIsLeftAsItIs()
    {
        var engine = await CreatedAsync(["empty/deeper"], ("a.txt", [1]), ("existing/b.txt", [2]), ("sub/deeper/c.txt", [3]));
        _ = engine.FileSystem.AddDirectory(EngineHarness.RestoredFile("existing"));

        var result = await engine.RestoreAsync();

        Assert.True(result.Value.IsSuccess);
        Assert.Equal(
            [
                EngineHarness.RestoredFile("empty"),
                EngineHarness.RestoredFile("empty/deeper"),
                EngineHarness.RestoredFile("sub"),
                EngineHarness.RestoredFile("sub/deeper"),
            ],
            engine.FileSystem.DirectoriesCreatedPrivate
        );
    }

    [Fact]
    internal async Task ARestoreIntoANewFolderCreatesThatFolderPrivate()
    {
        var engine = await CreatedAsync(("a.txt", [1]));

        var result = await engine.RestoreAsync();

        Assert.True(result.Value.IsSuccess);
        Assert.Equal([InMemoryFileSystem.Normalize(EngineHarness.RestorePath)], engine.FileSystem.DirectoriesCreatedPrivate);
    }

    [Fact]
    internal async Task NothingIsWrittenThroughALinkInsideTheDestination()
    {
        var engine = await CreatedAsync(("sub/a.txt", [1]), ("b.txt", [2]));
        _ = engine.FileSystem.AddDirectory(EngineHarness.RestoredFile("sub"));
        engine.FileSystem.MarkReparsePoint(EngineHarness.RestoredFile("sub"));

        var result = await engine.RestoreAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DecryptionErrorFormat,
                    "sub/a.txt",
                    MessageAssert.Message(MessageCode.ReasonDataCorrupted)
                ),
            ],
            result.Value.Errors
        );
        Assert.False(engine.FileSystem.FileExists(EngineHarness.RestoredFile("sub/a.txt")));
        Assert.Equal(1, result.Value.ProcessedFiles);
    }

    [Fact]
    internal async Task EveryFileBehindALinkIsRefusedAndNotOnlyTheFirst()
    {
        var engine = await CreatedAsync(FilesInOneFolder(EngineLimits.MaximumConcurrentFiles + 1));
        _ = engine.FileSystem.AddDirectory(EngineHarness.RestoredFile("sub"));
        engine.FileSystem.MarkReparsePoint(EngineHarness.RestoredFile("sub"));

        var result = await engine.RestoreAsync();

        Assert.Equal(EngineLimits.MaximumConcurrentFiles + 2, result.Errors.Count);
        Assert.Empty(engine.FileSystem.FileNamesIn(EngineHarness.RestoredFile("sub")));
    }

    [Fact]
    internal async Task AFolderIsCheckedAndCreatedAtMostOncePerWorkerHoweverManyFilesItHolds()
    {
        var files = FilesInOneFolder(EngineLimits.MaximumConcurrentFiles * 3);
        var engine = await CreatedAsync(files);
        var folder = EngineHarness.RestoredFile("sub");

        var result = await engine.RestoreAsync();

        Assert.Equal(files.Length, result.Value.ProcessedFiles);
        Assert.InRange(engine.FileSystem.CountOf(FileOperation.CreateDirectory, folder), 1, EngineLimits.MaximumConcurrentFiles);
        Assert.InRange(engine.FileSystem.CountOf(FileOperation.Probe, folder), 3, EngineLimits.MaximumConcurrentFiles * 4);
    }

    [Fact]
    internal async Task AFolderDeletedDuringTheRestoreIsCreatedAgainForTheNextFile()
    {
        var workers = EngineLimits.MaximumConcurrentFiles;
        var files = FilesInOneFolder(workers + 1);
        var engine = await CreatedAsync(files);
        var folder = EngineHarness.RestoredFile("sub");
        var everyWorkerIsWriting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publishing = 0;
        var writes = 0;
        var createdBefore = 0;
        engine.FileSystem.BeforePublish = _ =>
        {
            if (Interlocked.Increment(ref publishing) == workers)
            {
                createdBefore = engine.FileSystem.CountOf(FileOperation.CreateDirectory, folder);
                everyWorkerIsWriting.SetResult();
            }

            return everyWorkerIsWriting.Task;
        };
        engine.FileSystem.Fault = (operation, _) =>
            operation is FileOperation.Write && Interlocked.Increment(ref writes) == workers + 1
                ? new DirectoryNotFoundException()
                : null;

        var result = await engine.RestoreAsync();

        Assert.Empty(result.Value.Errors);
        Assert.Equal(files.Length, result.Value.ProcessedFiles);
        Assert.Equal(files.Length, engine.FileSystem.FileNamesIn(folder).Count);
        Assert.Equal(createdBefore + 1, engine.FileSystem.CountOf(FileOperation.CreateDirectory, folder));
    }

    [Fact]
    internal async Task AFolderThatKeepsDisappearingFailsItsFilesInsteadOfBeingRetriedForever()
    {
        var files = FilesInOneFolder(EngineLimits.MaximumConcurrentFiles + 1);
        var engine = await CreatedAsync([.. files, ("top.txt", [1])]);
        engine.FileSystem.Fault = static (operation, path) =>
            operation is FileOperation.Write && !path.EndsWith("top.txt", StringComparison.Ordinal)
                ? new DirectoryNotFoundException()
                : null;

        var result = await engine.RestoreAsync();

        Assert.Equal(1, result.Value.ProcessedFiles);
        MessageAssert.Equal(
            files
                .Select(static file => file.Path)
                .Order(StringComparer.Ordinal)
                .Select(static path => MessageAssert.Message(
                    MessageCode.DecryptionErrorFormat,
                    path,
                    MessageAssert.Message(MessageCode.ReasonFileNotFound)
                )),
            result.Value.Errors
        );
    }

    [Fact]
    internal async Task MetadataThatCannotBeAppliedLeavesTheRestoredFileInPlace()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        engine.FileSystem.Fault = (operation, _) => operation is FileOperation.ApplyMetadata ? new PlatformNotSupportedException() : null;

        var result = await engine.RestoreAsync();

        Assert.True(result.Value.IsSuccess);
        Assert.Equal([1], engine.FileSystem.ReadFile(EngineHarness.RestoredFile("a.txt")));
    }

    [Fact]
    internal async Task RestoredFilesAreFlushedOnlyWhenReplacingWhileTheBackupItselfAlwaysIs()
    {
        var engine = await CreatedAsync(("a.txt", [1]));

        _ = await engine.RestoreAsync();

        Assert.Equal(
            [
                (Path.Join(EngineHarness.ChunksPath, Assert.Single(engine.PackFiles())), WriteDurability.Always),
                (EngineHarness.ManifestPath, WriteDurability.Always),
                (EngineHarness.RestoredFile("a.txt"), WriteDurability.WhenReplacing),
            ],
            engine.FileSystem.Writes
        );
    }

    [Fact]
    internal async Task ARestoredFileIsCreatedWithItsRecordedModeEvenIfItsMetadataCannotBeApplied()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("private.key", [1]);
        _ = engine.AddSourceFile("notes.txt", [2]);
        engine.FileSystem.SetAttributes(EngineHarness.SourceFile("private.key"), isReadOnly: false, isHidden: false, unixMode: 384);
        Assert.True((await engine.CreateAsync()).IsSuccess);
        engine.FileSystem.Fault = (operation, _) => operation is FileOperation.ApplyMetadata ? new IOException() : null;

        var result = await engine.RestoreAsync();

        Assert.True(result.Value.IsSuccess);
        Assert.Equal(384, engine.FileSystem.MetadataOf(EngineHarness.RestoredFile("private.key")).UnixMode);
        Assert.Null(engine.FileSystem.MetadataOf(EngineHarness.RestoredFile("notes.txt")).UnixMode);
    }

    [Theory]
    [InlineData(0b110_100_000, 0b110_000_000)]
    [InlineData(0b110_110_000, 0b110_000_000)]
    [InlineData(0b111_101_000, 0b111_000_000)]
    [InlineData(0b110_110_100, 0b110_100_100)]
    [InlineData(0b111_101_001, 0b111_001_001)]
    [InlineData(0b110_100_100, 0b110_100_100)]
    [InlineData(0b111_101_101, 0b111_101_101)]
    [InlineData(0b110_110_110, 0b110_110_110)]
    [InlineData(0b110_000_100, 0b110_000_100)]
    [InlineData(0b100_000_000, 0b100_000_000)]
    internal async Task AccessOnlyTheGroupHadIsNeverGivenToTheGroupOfTheRestoredFile(int recorded, int restored)
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        engine.FileSystem.SetAttributes(EngineHarness.SourceFile("a.txt"), isReadOnly: false, isHidden: false, unixMode: recorded);
        Assert.True((await engine.CreateAsync()).IsSuccess);

        Assert.True((await engine.RestoreAsync()).Value.IsSuccess);
        var applied = engine.FileSystem.MetadataOf(EngineHarness.RestoredFile("a.txt")).UnixMode;
        engine.FileSystem.Fault = static (operation, _) => operation is FileOperation.ApplyMetadata ? new IOException() : null;
        Assert.True((await engine.RestoreAsync()).Value.IsSuccess);
        var created = engine.FileSystem.MetadataOf(EngineHarness.RestoredFile("a.txt")).UnixMode;

        Assert.Equal(recorded, Assert.Single((await engine.ReadManifestAsync()).Files).UnixMode);
        Assert.Equal(restored, applied);
        Assert.Equal(restored, created);
    }

    [Fact]
    internal async Task RecordedMetadataIsAppliedBeforeTheFileIsPutInPlaceAndNotAfterwards()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var restored = EngineHarness.RestoredFile("a.txt");
        int? appliedBefore = null;
        engine.FileSystem.BeforePublish = _ =>
        {
            Assert.False(engine.FileSystem.FileExists(restored));
            appliedBefore = AppliedCount(engine);
            return Task.CompletedTask;
        };

        var result = await engine.RestoreAsync();

        Assert.True(result.Value.IsSuccess);
        Assert.Equal(1, appliedBefore);
        Assert.Equal(1, AppliedCount(engine));

        static int AppliedCount(EngineHarness engine)
        {
            return engine.FileSystem.Log.Count(static entry => entry.Operation is FileOperation.ApplyMetadata);
        }
    }

    [Fact]
    internal async Task AnUnexpectedFailureStopsTheRestore()
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]));
        engine.FileSystem.Fault = (operation, _) =>
            operation is FileOperation.Write ? new InvalidOperationException("writer crashed") : null;

        var result = await engine.RestoreAsync();

        MessageAssert.Equal([MessageAssert.Message(MessageCode.UnexpectedErrorFormat, "writer crashed")], result.Errors);
    }

    [Fact]
    internal async Task ADestinationTypedWithATrailingSeparatorRestoresTopLevelFiles()
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("sub/b.txt", [2]));

        var result = await engine.Restorer.RestoreAsync(
            EngineHarness.BackupPath,
            EngineHarness.RestorePath + Path.DirectorySeparatorChar,
            EngineHarness.Password,
            NullProgress<BackupStatus>.Instance,
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Empty(result.Value.Errors);
        Assert.Equal([1], engine.FileSystem.ReadFile(EngineHarness.RestoredFile("a.txt")));
    }

    [Fact]
    internal async Task AnIntactBackupVerifiesEveryFile()
    {
        var engine = await CreatedAsync(("a.txt", DeterministicData.CompressibleBytes(3000, 3)), ("b.txt", [1]), ("empty.txt", []));
        var progress = new RecordingProgress<BackupStatus>();

        var result = await engine.VerifyAsync(progress);

        Assert.True(result.Value.IsSuccess);
        Assert.Equal(3, result.Value.ProcessedFiles);
        Assert.Equal(3001, result.Value.TotalBytes);
        Assert.Empty(result.Value.Warnings);
        Assert.Equal(new BackupStatus(0, 3, 0, 3001, TimeSpan.Zero), progress.Reports[0]);
        Assert.Equal(3, progress.Reports.Max(static status => status.ProcessedFiles));
        Assert.False(engine.FileSystem.DirectoryExists(EngineHarness.RestorePath));
    }

    [Fact]
    internal async Task VerifyingWithTheWrongPasswordOrNoBackupIsReported()
    {
        var engine = new EngineHarness();
        _ = engine.FileSystem.AddDirectory(EngineHarness.BackupPath);

        MessageAssert.Codes([MessageCode.ManifestRequiredForVerify], (await engine.VerifyAsync()).Errors);

        _ = engine.AddSourceFile("a.txt", [1]);
        _ = await engine.CreateAsync();

        MessageAssert.Codes([MessageCode.VerifyInvalidPassword], (await engine.VerifyAsync(password: TestPasswords.OtherStrong)).Errors);
    }

    [Fact]
    internal async Task TheSmallChunksOfAPackAreReadAtOnceAndReportedOneByOne()
    {
        var engine = await CreatedAsync(SmallFiles);
        var chunks = await StoredChunksAsync(engine);
        var progress = new RecordingProgress<BackupStatus>();

        var result = await engine.VerifyAsync(progress);

        Assert.True(result.Value.IsSuccess);
        Assert.Equal(5, result.Value.ProcessedFiles);
        Assert.Equal([(0L, chunks[^1].Offset + chunks[^1].Length)], Assert.Single(engine.FileSystem.RandomAccessFiles).Reads);
        Assert.Equal(
            [(0, 0L), (0, 100L), (1, 100L), (1, 200L), (2, 200L), (2, 300L), (3, 300L), (3, 400L), (4, 400L), (4, 500L), (5, 500L)],
            progress.Reports.Select(static status => (status.ProcessedFiles, status.ProcessedBytes))
        );
    }

    [Fact]
    internal async Task ADamagedChunkInTheMiddleOfARunFailsOnlyItsFile()
    {
        var engine = await CreatedAsync(SmallFiles);
        await DamageChunkOfAsync(engine, "2.bin");

        var result = await engine.VerifyAsync();

        MessageAssert.Equal(
            [MessageAssert.Message(MessageCode.IntegrityErrorFormat, "2.bin", MessageAssert.Message(MessageCode.ReasonDataCorrupted))],
            result.Value.Errors
        );
        MessageAssert.Equal([MessageAssert.Message(MessageCode.DamagedChunksSetAsideFormat, 1)], result.Value.Warnings);
        Assert.Equal(4, result.Value.ProcessedFiles);
        Assert.Single(Assert.Single(engine.FileSystem.RandomAccessFiles).Reads);
    }

    [Fact]
    internal async Task ATruncatedPackFailsTheFilesPastItsEndAndStillReadsTheOthers()
    {
        var engine = await CreatedAsync(SmallFiles);
        var chunks = await StoredChunksAsync(engine);
        var pack = Path.Join(EngineHarness.ChunksPath, Assert.Single(engine.PackFiles()));
        engine.FileSystem.WriteFile(pack, engine.FileSystem.ReadFile(pack)[..(chunks[3].Offset + 1)]);
        var manifest = await engine.ReadManifestAsync();
        var corrupted = MessageAssert.Message(MessageCode.ReasonDataCorrupted);

        var result = await engine.VerifyAsync();

        MessageAssert.Equal(
            manifest.Files
                .Where(file => file.Chunks[0].Offset >= chunks[3].Offset)
                .Select(static file => file.OriginalPath)
                .Order(StringComparer.Ordinal)
                .Select(path => MessageAssert.Message(MessageCode.IntegrityErrorFormat, path, corrupted)),
            result.Value.Errors
        );
        Assert.Equal(2, result.Value.Errors.Count);
        MessageAssert.Equal([MessageAssert.Message(MessageCode.DamagedChunksSetAsideFormat, 2)], result.Value.Warnings);
        Assert.Equal(3, result.Value.ProcessedFiles);
        Assert.Equal(
            chunks.Take(3).Select(static chunk => ((long)chunk.Offset, chunk.Length)),
            Assert.Single(engine.FileSystem.RandomAccessFiles).Reads
        );
    }

    [Fact]
    internal async Task ARunThatCannotBeReadIsReadChunkByChunkSoOnlyTheUnreadableOneFails()
    {
        var engine = await CreatedAsync(SmallFiles);
        var chunks = await StoredChunksAsync(engine);
        var manifest = await engine.ReadManifestAsync();
        var unreadable = manifest.Files.Single(static file => file.OriginalPath == "2.bin").Chunks[0];
        engine.FileSystem.ReadFault = (offset, length) =>
            offset <= unreadable.Offset && unreadable.Offset < offset + length ? new IOException("bad sector") : null;

        var result = await engine.VerifyAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.IntegrityErrorFormat,
                    "2.bin",
                    MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "bad sector")
                ),
            ],
            result.Value.Errors
        );
        Assert.Empty(result.Value.Warnings);
        Assert.Equal(4, result.Value.ProcessedFiles);
        Assert.Equal(
            [
                (0L, chunks[^1].Offset + chunks[^1].Length),
                .. chunks.Select(static chunk => ((long)chunk.Offset, chunk.Length)),
            ],
            Assert.Single(engine.FileSystem.RandomAccessFiles).Reads
        );
    }

    [Fact]
    internal async Task ACancelledVerificationChecksNoMoreChunksOfTheRunItRead()
    {
        var engine = await CreatedAsync(SmallFiles);
        using var cancellation = new CancellationTokenSource();
        engine.FileSystem.ReadFault = (_, _) =>
        {
            cancellation.Cancel();
            return null;
        };
        var progress = new RecordingProgress<BackupStatus>();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => engine.Restorer.VerifyAsync(EngineHarness.BackupPath, EngineHarness.Password, progress, cancellation.Token)
        );

        Assert.Equal([0L], progress.Reports.Select(static status => status.ProcessedBytes));
    }

    [Fact]
    internal async Task ADamagedChunkFailsEveryFileHoldingItAndSetsItsPackAside()
    {
        var shared = DeterministicData.RandomBytes(500, 4);
        var engine = await CreatedAsync(("one.bin", shared), ("two.bin", shared), ("three.bin", [9]));
        var pack = Assert.Single(engine.PackFiles());
        await DamageChunkOfAsync(engine, "one.bin");

        var result = await engine.VerifyAsync();

        var corrupted = MessageAssert.Message(MessageCode.ReasonDataCorrupted);
        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.IntegrityErrorFormat, "one.bin", corrupted),
                MessageAssert.Message(MessageCode.IntegrityErrorFormat, "two.bin", corrupted),
            ],
            result.Value.Errors
        );
        MessageAssert.Equal([MessageAssert.Message(MessageCode.DamagedChunksSetAsideFormat, 1)], result.Value.Warnings);
        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.Equal([pack + BackupConstants.QuarantineExtension], engine.FileSystem.FileNamesIn(EngineHarness.ChunksPath));
    }

    [Fact]
    internal async Task ASetAsidePackIsStillReadForItsUndamagedChunks()
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]));
        var pack = Path.Join(EngineHarness.ChunksPath, Assert.Single(engine.PackFiles()));
        engine.FileSystem.MoveFile(pack, pack + BackupConstants.QuarantineExtension);

        var verified = await engine.VerifyAsync();
        var restored = await engine.RestoreAsync();

        Assert.True(verified.Value.IsSuccess);
        Assert.True(restored.Value.IsSuccess);
        Assert.Equal([2], engine.FileSystem.ReadFile(EngineHarness.RestoredFile("b.txt")));
    }

    [Fact]
    internal async Task AMissingPackIsReportedWithoutSettingAnythingAside()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        engine.FileSystem.DeleteFile(Path.Join(EngineHarness.ChunksPath, Assert.Single(engine.PackFiles())));

        var result = await engine.VerifyAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.IntegrityErrorFormat,
                    "a.txt",
                    MessageAssert.Message(MessageCode.ReasonChunkMissing)
                ),
            ],
            result.Value.Errors
        );
        Assert.Empty(result.Value.Warnings);
        Assert.Equal(0, engine.FileSystem.CountOf(FileOperation.MoveFile));
    }

    [Fact]
    internal async Task APackThatCannotBeSetAsideRaisesNoWarning()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        await DamageChunkOfAsync(engine, "a.txt");
        engine.FileSystem.Fault = (operation, _) => operation is FileOperation.MoveFile ? new UnauthorizedAccessException() : null;

        var result = await engine.VerifyAsync();

        MessageAssert.Codes([MessageCode.IntegrityErrorFormat], result.Value.Errors);
        Assert.Empty(result.Value.Warnings);
    }

    [Fact]
    internal async Task DamagedPacksBehindALinkedChunksFolderAreReportedButNeverRenamed()
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]));
        var pack = Assert.Single(engine.PackFiles());
        await DamageChunkOfAsync(engine, "a.txt");
        engine.FileSystem.MarkReparsePoint(EngineHarness.ChunksPath);

        var result = await engine.VerifyAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.IntegrityErrorFormat,
                    "a.txt",
                    MessageAssert.Message(MessageCode.ReasonDataCorrupted)
                ),
            ],
            result.Value.Errors
        );
        Assert.Empty(result.Value.Warnings);
        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.Equal(0, engine.FileSystem.CountOf(FileOperation.MoveFile));
        Assert.Equal([pack], engine.FileSystem.FileNamesIn(EngineHarness.ChunksPath));
    }

    [Fact]
    internal async Task AChunksFolderReplacedByALinkDuringTheVerificationIsLeftUntouched()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var pack = Assert.Single(engine.PackFiles());
        await DamageChunkOfAsync(engine, "a.txt");
        engine.FileSystem.ReadFault = (_, _) =>
        {
            engine.FileSystem.MarkReparsePoint(EngineHarness.ChunksPath);
            return null;
        };

        var result = await engine.VerifyAsync();

        MessageAssert.Codes([MessageCode.IntegrityErrorFormat], result.Value.Errors);
        Assert.Empty(result.Value.Warnings);
        Assert.Equal([pack], engine.FileSystem.FileNamesIn(EngineHarness.ChunksPath));
    }

    [Fact]
    internal async Task ADamagedPackIsStillSetAsideWhenTheChosenBackupFolderIsItselfALink()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var pack = Assert.Single(engine.PackFiles());
        await DamageChunkOfAsync(engine, "a.txt");
        engine.FileSystem.MarkReparsePoint(EngineHarness.BackupPath);

        var result = await engine.VerifyAsync();

        MessageAssert.Equal([MessageAssert.Message(MessageCode.DamagedChunksSetAsideFormat, 1)], result.Value.Warnings);
        Assert.Equal([pack + BackupConstants.QuarantineExtension], engine.FileSystem.FileNamesIn(EngineHarness.ChunksPath));
    }

    private static Task<EngineHarness> CreatedAsync(params (string Path, byte[] Content)[] files)
    {
        return CreatedAsync([], files);
    }

    private static async Task<EngineHarness> CreatedAsync(IReadOnlyList<string> emptyFolders, params (string Path, byte[] Content)[] files)
    {
        var engine = new EngineHarness();

        foreach (var (path, content) in files)
        {
            _ = engine.AddSourceFile(path, content);
        }

        foreach (var folder in emptyFolders)
        {
            _ = engine.FileSystem.AddDirectory(EngineHarness.SourceFile(folder));
        }

        Assert.True((await engine.CreateAsync()).IsSuccess);
        return engine;
    }

    private static (string Path, byte[] Content)[] FilesInOneFolder(int count)
    {
        return [.. Enumerable.Range(0, count).Select(static index => ($"sub/{index}.bin", BitConverter.GetBytes(index)))];
    }

    private static async Task<List<ChunkManifestChunkRef>> StoredChunksAsync(EngineHarness engine)
    {
        var manifest = await engine.ReadManifestAsync();
        return [.. manifest.Files.SelectMany(static file => file.Chunks).OrderBy(static chunk => chunk.Offset)];
    }

    private static async Task DamageChunkOfAsync(EngineHarness engine, string relativePath)
    {
        var manifest = await engine.ReadManifestAsync();
        var chunk = manifest.Files.Single(file => file.OriginalPath == relativePath).Chunks[0];
        var packPath = BackupLayout.PackFilePath(EngineHarness.ChunksPath, chunk.Pack);
        var bytes = engine.FileSystem.ReadFile(packPath);
        bytes[chunk.Offset + chunk.Length - 1] ^= 0xFF;
        engine.FileSystem.WriteFile(packPath, bytes);
    }
}
