using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="BackupWriter"/> run in memory, where each step of a create or update can be made
/// to fail, so the tests pin what is left behind and reported at every failure point.
/// </summary>
public sealed class BackupWriterTests
{
    private static readonly DateTime Later = InMemoryFileSystem.DefaultWriteTime.AddHours(1);

    [Fact]
    internal async Task ACreateRecordsEveryFileAndEmptyFolderAndReportsWhatItLeftOut()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("b/two.txt", DeterministicData.CompressibleBytes(3000, 1));
        _ = engine.AddSourceFile("a.bin", DeterministicData.RandomBytes(100, 2));
        _ = engine.AddSourceFile("café.txt", [1]);
        _ = engine.AddSourceFile("cafe\u0301.txt", [2]);
        _ = engine.FileSystem.AddDirectory(EngineHarness.SourceFile("empty/inner"));
        engine.FileSystem.MarkReparsePoint(engine.AddSourceFile("link", [3]));
        engine.FileSystem.SetAttributes(EngineHarness.SourceFile("a.bin"), isReadOnly: true, isHidden: true, unixMode: null);
        var progress = new RecordingProgress<BackupStatus>();

        var result = await engine.CreateAsync(progress);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value.ProcessedFiles);
        Assert.Equal(4, result.Value.TotalFiles);
        Assert.Equal(3101, result.Value.TotalBytes);
        Assert.Null(result.Value.Update);
        MessageAssert.Codes([MessageCode.NameCollisionFormat], result.Value.Errors);
        MessageAssert.Codes([MessageCode.SourceLinksSkippedFormat], result.Value.Warnings);
        Assert.Equal(new BackupStatus(0, 3, 0, 3101, TimeSpan.Zero), progress.Reports[0]);
        Assert.Equal(3, progress.Reports.Max(static status => status.ProcessedFiles));

        var manifest = await engine.ReadManifestAsync();
        Assert.Equal(EngineHarness.DefaultHeader, manifest.Header);
        Assert.Equal(["a.bin", "b/two.txt", "café.txt"], manifest.Files.Select(static file => file.OriginalPath));
        Assert.Equal(ManifestFileAttributes.ReadOnly | ManifestFileAttributes.Hidden, manifest.Files[0].Attributes);
        Assert.Equal([1024, 1024, 952], manifest.Files[1].Chunks.Select(static chunk => chunk.Size));
        Assert.Equal(["empty/inner"], manifest.Directories);
        Assert.Single(engine.PackFiles());
    }

    [Fact]
    internal async Task ACreateOfAMissingSourceFails()
    {
        var engine = new EngineHarness();

        var result = await engine.CreateAsync();

        MessageAssert.Codes([MessageCode.SourcePathNotExist], result.Errors);
    }

    [Fact]
    internal async Task ACreateOfASourceWithNothingToBackUpFailsBeforeTouchingTheDestination()
    {
        var engine = new EngineHarness();
        engine.FileSystem.MarkInaccessible(engine.FileSystem.AddDirectory(EngineHarness.SourceFile("locked")));

        var result = await engine.CreateAsync();

        MessageAssert.Codes([MessageCode.NoFilesInSourceDirectory, MessageCode.InaccessibleFolderFormat], result.Errors);
        Assert.False(engine.FileSystem.DirectoryExists(EngineHarness.BackupPath));
    }

    [Fact]
    internal async Task AFileThatCannotBeReadIsReportedWhileTheOthersAreBackedUp()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("good.txt", [1, 2, 3]);
        var bad = engine.AddSourceFile("sub/bad.txt", [4, 5, 6]);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.OpenRead && path == bad ? new UnauthorizedAccessException() : null;

        var result = await engine.CreateAsync();

        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.Equal(2, result.Value.TotalFiles);
        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    Path.Join("sub", "bad.txt"),
                    MessageAssert.Message(MessageCode.ReasonAccessDenied)
                ),
            ],
            result.Value.Errors
        );
        Assert.Equal(["good.txt"], (await engine.ReadManifestAsync()).Files.Select(static file => file.OriginalPath));
    }

    [Fact]
    internal async Task ACreateWhereEveryFileFailsLeavesNoBackupBehind()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        _ = engine.AddSourceFile("b.txt", [2]);
        engine.FileSystem.Fault = (operation, _) => operation is FileOperation.OpenRead ? new IOException("locked") : null;

        var result = await engine.CreateAsync();

        MessageAssert.Codes(
            [MessageCode.AllFilesFailed, MessageCode.FileBackupErrorFormat, MessageCode.FileBackupErrorFormat],
            result.Errors
        );
        Assert.False(engine.FileSystem.FileExists(EngineHarness.ManifestPath));
        Assert.False(engine.FileSystem.DirectoryExists(EngineHarness.ChunksPath));
    }

    [Fact]
    internal async Task ACreateWhoseSourceIsLeftEmptyWhileItIsReadFailsAndKeepsThePreviousBackup()
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]), ("c.txt", [3]));
        var previousManifest = engine.FileSystem.ReadFile(EngineHarness.ManifestPath);
        var previousPacks = engine.PackFiles();
        EmptyTheSourceWhenReading(engine, EngineHarness.SourceFile("c.txt"));

        var result = await engine.CreateAsync();

        MessageAssert.Codes([MessageCode.SourcePathNotExist], result.Errors);
        Assert.Equal(previousManifest, engine.FileSystem.ReadFile(EngineHarness.ManifestPath));
        Assert.Equal(previousPacks, engine.PackFiles());
    }

    [Theory]
    [InlineData("in use")]
    [InlineData("region locked")]
    [InlineData("access denied")]
    internal async Task AFileThatIsHeldOrDeniedSaysNothingAboutTheSourceAndIsReportedOnItsOwn(string problem)
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        var bad = engine.AddSourceFile("b.txt", [2]);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.OpenRead && path == bad
                ? problem switch
                {
                    "in use" => new IOException(problem, unchecked((int)0x80070020)),
                    "region locked" => new IOException(problem, unchecked((int)0x80070021)),
                    _ => new UnauthorizedAccessException(problem),
                }
                : null;

        var result = await engine.CreateAsync();

        Assert.Equal(1, result.Value.ProcessedFiles);
        MessageAssert.Codes([MessageCode.FileBackupErrorFormat], result.Value.Errors);
        Assert.Equal(0, engine.FileSystem.CountOf(FileOperation.List, EngineHarness.SourcePath));
    }

    [Fact]
    internal async Task AnUpdateWhoseSourceIsLeftEmptyWhileItIsReadFailsAndKeepsThePreviousBackup()
    {
        EngineHarness engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]), ("old.txt", [3]));
        byte[] previousManifest = engine.FileSystem.ReadFile(EngineHarness.ManifestPath);
        IReadOnlyList<string> previousPacks = engine.PackFiles();
        engine.FileSystem.MoveFile(EngineHarness.SourceFile("old.txt"), EngineHarness.SourceFile("renamed.txt"));
        EmptyTheSourceWhenReading(engine, EngineHarness.SourceFile("renamed.txt"));

        Result<BackupResult> result = await engine.UpdateAsync();

        MessageAssert.Codes([MessageCode.SourcePathNotExist], result.Errors);
        Assert.Equal(previousManifest, engine.FileSystem.ReadFile(EngineHarness.ManifestPath));
        Assert.Equal(previousPacks, engine.PackFiles());
    }

    [Fact]
    internal async Task AnUpdateWhoseSourceIsLeftEmptyWhileItIsWalkedFailsAndKeepsThePreviousBackup()
    {
        EngineHarness engine = await CreatedAsync(("old/a.txt", [1]));
        byte[] previousManifest = engine.FileSystem.ReadFile(EngineHarness.ManifestPath);
        engine.FileSystem.MoveFile(EngineHarness.SourceFile("old/a.txt"), EngineHarness.SourceFile("renamed/a.txt"));
        _ = engine.FileSystem.AddDirectory(EngineHarness.SourceFile("renamed"));
        engine.FileSystem.MarkInaccessible(EngineHarness.SourceFile("renamed"));
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.List && path == EngineHarness.SourcePath ? new IOException("The device is not ready.") : null;

        Result<BackupResult> result = await engine.UpdateAsync();

        MessageAssert.Codes([MessageCode.SourcePathNotExist], result.Errors);
        Assert.Equal(previousManifest, engine.FileSystem.ReadFile(EngineHarness.ManifestPath));
    }

    [Theory]
    [InlineData(FileOperation.OpenRead)]
    [InlineData(FileOperation.GetMetadata)]
    internal async Task ARenamedFileThatCannotBeReadKeepsTheEntryOfItsOldName(FileOperation failing)
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("deleted.txt", [1]);
        _ = engine.AddSourceFile("old/a.txt", [2, 2], Later);
        Assert.True((await engine.CreateAsync()).IsSuccess);
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("deleted.txt"));
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("old/a.txt"));
        string renamed = engine.AddSourceFile("renamed/a.txt", [2, 2], Later);
        engine.FileSystem.Fault = (operation, path) =>
            operation == failing && path == renamed ? new IOException("The device is not ready.") : null;

        var result = await engine.UpdateAsync();

        MessageAssert.Codes([MessageCode.FileBackupErrorFormat], result.Value.Errors);
        Assert.Equal(new UpdateSummary(0, 1), result.Value.Update);
        Assert.Equal(["old/a.txt"], (await engine.ReadManifestAsync()).Files.Select(static file => file.OriginalPath));
        Assert.True((await engine.VerifyAsync()).Value.IsSuccess);

        engine.FileSystem.Fault = null;
        Result<BackupResult> next = await engine.UpdateAsync();

        Assert.Equal(new UpdateSummary(0, 1), next.Value.Update);
        Assert.Equal(["renamed/a.txt"], (await engine.ReadManifestAsync()).Files.Select(static file => file.OriginalPath));
    }

    [Fact]
    internal async Task ANewFileThatCannotBeReadDoesNotKeepADeletedFileItDoesNotMatch()
    {
        EngineHarness engine = await CreatedAsync(("deleted.txt", [1]), ("kept.txt", [2]));
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("deleted.txt"));
        string added = engine.AddSourceFile("new.txt", [1], Later);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.OpenRead && path == added ? new UnauthorizedAccessException() : null;

        Result<BackupResult> result = await engine.UpdateAsync();

        Assert.Equal(new UpdateSummary(1, 1), result.Value.Update);
        Assert.Equal(["kept.txt"], (await engine.ReadManifestAsync()).Files.Select(static file => file.OriginalPath));
    }

    [Fact]
    internal async Task AnUnexpectedFailureStopsTheWholeRunAndDeletesWhatItWrote()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", DeterministicData.RandomBytes(5000, 3));
        var crashing = engine.AddSourceFile("b.txt", [2]);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.GetMetadata && path == crashing ? new InvalidOperationException("metadata service crashed") : null;

        var result = await engine.CreateAsync();

        MessageAssert.Equal([MessageAssert.Message(MessageCode.UnexpectedErrorFormat, "metadata service crashed")], result.Errors);
        Assert.False(engine.FileSystem.FileExists(EngineHarness.ManifestPath));
        Assert.Empty(engine.PackFiles());
    }

    [Fact]
    internal async Task APackThatCannotBeWrittenFailsTheCreateAndPublishesNoManifest()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.Write && BackupLayout.IsPackFileName(Path.GetFileName(path)) ? new IOException("disk full") : null;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.CreateAsync());

        Assert.Equal("disk full", exception.Message);
        Assert.False(engine.FileSystem.FileExists(EngineHarness.ManifestPath));
        Assert.Empty(engine.PackFiles());
    }

    [Fact]
    internal async Task AManifestThatCannotBeWrittenFailsTheCreateAndLeavesThePreviousBackupAsItWas()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        Assert.True((await engine.CreateAsync()).IsSuccess);
        var previousManifest = engine.FileSystem.ReadFile(EngineHarness.ManifestPath);
        var previousPacks = engine.PackFiles();
        _ = engine.AddSourceFile("b.txt", [2]);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.Write && path == EngineHarness.ManifestPath ? new IOException("read-only media") : null;

        var result = await engine.CreateAsync();

        MessageAssert.Codes([MessageCode.ManifestWriteFailedFormat], result.Errors);
        Assert.Equal(previousManifest, engine.FileSystem.ReadFile(EngineHarness.ManifestPath));
        Assert.Equal(previousPacks, engine.PackFiles());
    }

    [Fact]
    internal async Task ACreateReplacingABackupPrunesItsPacksOnlyOnceTheNewManifestIsPublished()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        _ = await engine.CreateAsync();
        var previousPacks = engine.PackFiles();
        _ = engine.FileSystem.AddFile(Path.Join(EngineHarness.BackupPath, ".0123456789abcdef01234567.tmp"), [9]);

        var result = await engine.CreateAsync();

        Assert.True(result.IsSuccess);
        var packs = engine.PackFiles();
        Assert.Single(packs);
        Assert.DoesNotContain(previousPacks[0], packs);
        Assert.Equal([BackupConstants.ManifestFileName], engine.FileSystem.FileNamesIn(EngineHarness.BackupPath));
    }

    [Fact]
    internal async Task ACreateIntoAFolderWithoutAManifestDeletesWhatACrashedRunLeftBeforeItWritesAnything()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        _ = AddLeftoverPack(engine);
        _ = AddLeftoverPack(engine, BackupConstants.QuarantineExtension);
        _ = engine.FileSystem.AddFile(Path.Join(EngineHarness.BackupPath, BackupLayout.NewTemporaryFileName()), [9]);
        engine.FileSystem.Fault = FailPackWrites;

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.CreateAsync());

        Assert.Empty(engine.FileSystem.FileNamesIn(EngineHarness.BackupPath));
        Assert.False(engine.FileSystem.DirectoryExists(EngineHarness.ChunksPath));
    }

    [Theory]
    [InlineData("manifest.bzc")]
    [InlineData("MANIFEST.BZC")]
    internal async Task ACreateOverAFolderWithAManifestDeletesNothingBeforeItPublishes(string manifestName)
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        _ = engine.FileSystem.AddFile(Path.Join(EngineHarness.BackupPath, manifestName), [7]);
        var pack = AddLeftoverPack(engine);
        engine.FileSystem.Fault = FailPackWrites;

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.CreateAsync());

        Assert.Equal([manifestName], engine.FileSystem.FileNamesIn(EngineHarness.BackupPath));
        Assert.Equal([pack], engine.PackFiles());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task ACreateIntoAFolderThatCannotBeListedDeletesNothingBeforeItPublishes(bool deviceError)
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        _ = engine.FileSystem.AddFile(EngineHarness.ManifestPath, [7]);
        var pack = AddLeftoverPack(engine);
        var listed = false;
        engine.FileSystem.Fault = (operation, path) =>
        {
            if (operation is FileOperation.List && path == EngineHarness.BackupPath && !listed)
            {
                listed = true;
                return deviceError ? new IOException("I/O device error") : new UnauthorizedAccessException();
            }

            return FailPackWrites(operation, path);
        };

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.CreateAsync());

        Assert.True(listed);
        Assert.Equal([BackupConstants.ManifestFileName], engine.FileSystem.FileNamesIn(EngineHarness.BackupPath));
        Assert.Equal([pack], engine.PackFiles());
    }

    [Fact]
    internal async Task CancellingACreateDeletesThePacksItWroteAndPublishesNothing()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", DeterministicData.RandomBytes(3000, 4));
        var last = engine.AddSourceFile("z.txt", [1]);
        using var cancellation = new CancellationTokenSource();
        engine.FileSystem.Fault = (operation, path) =>
        {
            if (operation is FileOperation.GetMetadata && path == last)
            {
                cancellation.Cancel();
            }

            return null;
        };

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => engine.Writer.CreateAsync(
                EngineHarness.SourcePath,
                EngineHarness.BackupPath,
                EngineHarness.Password,
                EngineHarness.DefaultHeader,
                NullProgress<BackupStatus>.Instance,
                null,
                cancellation.Token
            )
        );

        Assert.False(engine.FileSystem.FileExists(EngineHarness.ManifestPath));
        Assert.Empty(engine.PackFiles());
    }

    [Fact]
    internal async Task ACreateInAScopeWorksFromTheWalkValidationMade()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        using var scope = new OperationScope();
        _ = await scope.ScanSourceAsync(engine.FileSystem, EngineHarness.SourcePath, TestContext.Current.CancellationToken);

        var result = await engine.CreateAsync(scope: scope);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, engine.FileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task AnUpdateCarriesOverUnchangedFilesWithoutReadingThem()
    {
        var engine = await CreatedAsync(("a.txt", [1, 2]), ("b.txt", [3, 4]));
        var before = await engine.ReadManifestAsync();
        var reads = engine.FileSystem.CountOf(FileOperation.OpenRead);

        var result = await engine.UpdateAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(new UpdateSummary(2, 0), result.Value.Update);
        Assert.Equal(0, result.Value.TotalFiles);
        Assert.Equal(reads, engine.FileSystem.CountOf(FileOperation.OpenRead));
        Assert.Equal(ManifestText.Describe(before.Files), ManifestText.Describe((await engine.ReadManifestAsync()).Files));
    }

    [Fact]
    internal async Task AnUpdateRewritesChangedFilesAddsNewOnesAndRemovesDeletedOnes()
    {
        var engine = await CreatedAsync(("keep.txt", [1]), ("change.txt", [2]), ("delete.txt", [3]));
        _ = engine.AddSourceFile("change.txt", [2, 2], Later);
        _ = engine.AddSourceFile("new.txt", [4]);
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("delete.txt"));
        var progress = new RecordingProgress<BackupStatus>();

        var result = await engine.UpdateAsync(progress);

        Assert.Equal(new UpdateSummary(1, 1), result.Value.Update);
        Assert.Equal(2, result.Value.ProcessedFiles);
        Assert.Equal(3, result.Value.TotalBytes);
        Assert.Equal(new BackupStatus(0, 2, 0, 3, TimeSpan.Zero), progress.Reports[0]);
        var manifest = await engine.ReadManifestAsync();
        Assert.Equal(["change.txt", "keep.txt", "new.txt"], manifest.Files.Select(static file => file.OriginalPath));
        Assert.Equal(Later, manifest.Files[0].LastWriteTimeUtc);
        Assert.True((await engine.VerifyAsync()).Value.IsSuccess);
    }

    [Fact]
    internal async Task AFileWhoseOnlyTimeChangedIsReadAgainButStoresNothingNew()
    {
        var engine = await CreatedAsync(("a.txt", DeterministicData.RandomBytes(2000, 5)));
        var packs = engine.PackFiles();
        _ = engine.AddSourceFile("a.txt", DeterministicData.RandomBytes(2000, 5), Later);

        var result = await engine.UpdateAsync();

        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.Equal(packs, engine.PackFiles());
        Assert.Equal(Later, (await engine.ReadManifestAsync()).Files[0].LastWriteTimeUtc);
    }

    [Fact]
    internal async Task AChangedFileThatCannotBeReadKeepsItsPreviousEntry()
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]));
        var before = (await engine.ReadManifestAsync()).Files[1];
        var changed = engine.AddSourceFile("b.txt", [2, 2], Later);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.OpenRead && path == changed ? new IOException("in use", unchecked((int)0x80070020)) : null;

        var result = await engine.UpdateAsync();

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    "b.txt",
                    MessageAssert.Message(MessageCode.ReasonFileInUse)
                ),
            ],
            result.Value.Errors
        );
        Assert.Equal(new UpdateSummary(1, 0), result.Value.Update);
        Assert.Equal(ManifestText.Describe([before]), ManifestText.Describe([(await engine.ReadManifestAsync()).Files[1]]));
    }

    [Fact]
    internal async Task AFileWhoseMetadataCannotBeReadIsNeitherCarriedOverNorLost()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var before = await engine.ReadManifestAsync();
        engine.FileSystem.Fault = (operation, _) => operation is FileOperation.GetMetadata ? new UnauthorizedAccessException() : null;

        var result = await engine.UpdateAsync();

        Assert.Equal(0, result.Value.ProcessedFiles);
        Assert.Equal(1, result.Value.TotalFiles);
        MessageAssert.Codes([MessageCode.FileBackupErrorFormat], result.Value.Errors);
        Assert.Equal(ManifestText.Describe(before.Files), ManifestText.Describe((await engine.ReadManifestAsync()).Files));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal async Task AnUpdateMakesTheSamePlanWhateverOrderTheMetadataOfItsFilesArrivesIn(bool lastFirst)
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]), ("c.txt", [3]), ("d.txt", [4]));
        var unopenable = engine.AddSourceFile("b.txt", [2, 2], Later);
        var unknown = EngineHarness.SourceFile("c.txt");
        _ = engine.AddSourceFile("d.txt", [4, 4], Later);
        List<string> arrival = [EngineHarness.SourceFile("a.txt"), unopenable, unknown, EngineHarness.SourceFile("d.txt")];
        if (lastFirst)
        {
            arrival.Reverse();
        }

        var arrived = arrival.Select(static _ => new ManualResetEventSlim()).ToArray();
        engine.FileSystem.Fault = (operation, path) =>
        {
            if (operation is FileOperation.OpenRead && path == unopenable)
            {
                return new UnauthorizedAccessException();
            }

            if (operation is not FileOperation.GetMetadata)
            {
                return null;
            }

            var position = arrival.IndexOf(path);
            if (position > 0 && !arrived[position - 1].Wait(TimeSpan.FromSeconds(30)))
            {
                return new TimeoutException("The metadata of the files is not read at the same time.");
            }

            arrived[position].Set();
            return path == unknown ? new IOException("bad sector") : null;
        };

        var result = await engine.UpdateAsync();

        Assert.Equal(new UpdateSummary(1, 0), result.Value.Update);
        Assert.Equal(3, result.Value.TotalFiles);
        Assert.Equal(1, result.Value.ProcessedFiles);
        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    "b.txt",
                    MessageAssert.Message(MessageCode.ReasonAccessDenied)
                ),
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    "c.txt",
                    MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "bad sector")
                ),
            ],
            result.Value.Errors
        );
        Assert.Equal(
            [("a.txt", 1L), ("b.txt", 1L), ("c.txt", 1L), ("d.txt", 2L)],
            (await engine.ReadManifestAsync()).Files.Select(static file => (file.OriginalPath, file.TotalSize))
        );
    }

    [Fact]
    internal async Task CancellingAnUpdateWhileItReadsTheMetadataOfItsFilesStopsBeforeReadingTheRest()
    {
        var files = Enumerable
            .Range(0, EngineLimits.MaximumConcurrentFiles + 20)
            .Select(static index => ($"file{index:00}.txt", new byte[] { (byte)index }))
            .ToArray();
        var engine = await CreatedAsync(files);
        var lookupsOfTheCreate = engine.FileSystem.CountOf(FileOperation.GetMetadata);
        using var cancellation = new CancellationTokenSource();
        var started = 0;
        engine.FileSystem.Fault = (operation, _) =>
        {
            if (operation is FileOperation.GetMetadata)
            {
                if (Interlocked.Increment(ref started) is 1)
                {
                    cancellation.Cancel();
                }

                cancellation.Token.WaitHandle.WaitOne();
            }

            return null;
        };

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => engine.Writer.UpdateAsync(
                EngineHarness.SourcePath,
                EngineHarness.BackupPath,
                EngineHarness.Password,
                NullProgress<BackupStatus>.Instance,
                null,
                cancellation.Token
            )
        );

        Assert.InRange(
            engine.FileSystem.CountOf(FileOperation.GetMetadata) - lookupsOfTheCreate,
            1,
            EngineLimits.MaximumConcurrentFiles
        );
    }

    [Fact]
    internal async Task AnUnexpectedFailureToReadTheMetadataOfAFileReachesTheCallerOfTheUpdateAsItWasThrown()
    {
        var engine = await CreatedAsync(("a.txt", [1]), ("b.txt", [2]), ("c.txt", [3]));
        var crash = new InvalidOperationException("metadata service crashed");
        engine.FileSystem.Fault = (operation, _) => operation is FileOperation.GetMetadata ? crash : null;

        Assert.Same(crash, await Assert.ThrowsAsync<InvalidOperationException>(() => engine.UpdateAsync()));
    }

    [Fact]
    internal async Task FilesBelowAFolderThatCannotBeReadAreKept()
    {
        var engine = await CreatedAsync(("locked/a.txt", [1]), ("open/b.txt", [2]));
        engine.FileSystem.MarkInaccessible(EngineHarness.SourceFile("locked"));

        var result = await engine.UpdateAsync();

        Assert.Equal(new UpdateSummary(2, 0), result.Value.Update);
        MessageAssert.Codes([MessageCode.InaccessibleFolderFormat], result.Value.Errors);
        Assert.Equal(["locked/a.txt", "open/b.txt"], (await engine.ReadManifestAsync()).Files.Select(static file => file.OriginalPath));
    }

    [Fact]
    internal async Task ChunksWhosePackWentMissingAreStoredAgainFromTheSource()
    {
        var engine = await CreatedAsync(("a.txt", DeterministicData.RandomBytes(1500, 6)));
        var oldPack = Assert.Single(engine.PackFiles());
        engine.FileSystem.DeleteFile(Path.Join(EngineHarness.ChunksPath, oldPack));

        var result = await engine.UpdateAsync();

        Assert.Equal(new UpdateSummary(0, 0), result.Value.Update);
        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.NotEqual(oldPack, Assert.Single(engine.PackFiles()));
        Assert.True((await engine.VerifyAsync()).Value.IsSuccess);
    }

    [Fact]
    internal async Task AnUpdateWithTheWrongPasswordChangesNothing()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var manifest = engine.FileSystem.ReadFile(EngineHarness.ManifestPath);
        _ = engine.AddSourceFile("b.txt", [2]);

        var result = await engine.UpdateAsync(password: TestPasswords.OtherStrong);

        MessageAssert.Codes([MessageCode.InvalidPassword], result.Errors);
        Assert.Equal(manifest, engine.FileSystem.ReadFile(EngineHarness.ManifestPath));
    }

    [Fact]
    internal async Task AnUpdateNeedsABackupToUpdateAndASourceToReadFrom()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);

        MessageAssert.Codes([MessageCode.ManifestRequiredForUpdate], (await engine.UpdateAsync()).Errors);

        Assert.True((await engine.CreateAsync()).IsSuccess);
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("a.txt"));
        engine.FileSystem.DeleteEmptyDirectory(EngineHarness.SourcePath);

        MessageAssert.Codes([MessageCode.SourcePathNotExist], (await engine.UpdateAsync()).Errors);
    }

    [Fact]
    internal async Task AnUpdateWhoseManifestCannotBeWrittenKeepsTheBackupAsItWas()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var manifest = engine.FileSystem.ReadFile(EngineHarness.ManifestPath);
        var packs = engine.PackFiles();
        _ = engine.AddSourceFile("b.txt", [2]);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.Write && path == EngineHarness.ManifestPath ? new IOException("no space") : null;

        var result = await engine.UpdateAsync();

        MessageAssert.Equal(
            [MessageAssert.Message(MessageCode.ManifestWriteFailedFormat, "no space")],
            result.Errors
        );
        Assert.Equal(manifest, engine.FileSystem.ReadFile(EngineHarness.ManifestPath));
        Assert.Equal(packs, engine.PackFiles());
    }

    [Fact]
    internal async Task ARewrittenPackThatCannotBeWrittenIsGivenUpAndTheFilesTheUpdateReadAreStillPublished()
    {
        var engine = await CreatedAsync(
            ("kept.bin", DeterministicData.RandomBytes(4000, 7)),
            ("removed.bin", DeterministicData.RandomBytes(4000, 8))
        );
        var oldPack = Assert.Single(engine.PackFiles());
        var kept = (await engine.ReadManifestAsync()).Files[0];
        _ = engine.AddSourceFile("new.bin", DeterministicData.RandomBytes(4000, 9));
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("removed.bin"));
        var packWrites = 0;
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.Write
            && BackupLayout.IsPackFileName(Path.GetFileName(path))
            && Interlocked.Increment(ref packWrites) is 2
                ? new IOException("disk full")
                : null;

        var result = await engine.UpdateAsync();

        Assert.Equal(1, result.Value.ProcessedFiles);
        Assert.Empty(result.Value.Errors);
        Assert.Equal(2, packWrites);
        var manifest = await engine.ReadManifestAsync();
        Assert.Equal(["kept.bin", "new.bin"], manifest.Files.Select(static file => file.OriginalPath));
        Assert.Equal(ManifestText.Describe(kept), ManifestText.Describe(manifest.Files[0]));
        Assert.Equal(2, engine.PackFiles().Count);
        Assert.Contains(oldPack, engine.PackFiles());
        Assert.True((await engine.VerifyAsync()).Value.IsSuccess);
    }

    [Fact]
    internal async Task AnUpdateDeletesWhatACrashedRunLeftBeforeItWritesAnythingAndKeepsEveryPackItsManifestReferences()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var damaged = Assert.Single(engine.PackFiles());
        _ = engine.AddSourceFile("b.txt", [2]);
        Assert.True((await engine.UpdateAsync()).IsSuccess);
        var healthy = Assert.Single(engine.PackFiles(), pack => pack != damaged);
        var setAside = damaged + BackupConstants.QuarantineExtension;
        engine.FileSystem.MoveFile(Path.Join(EngineHarness.ChunksPath, damaged), Path.Join(EngineHarness.ChunksPath, setAside));
        _ = AddLeftoverPack(engine);
        _ = AddLeftoverPack(engine, BackupConstants.QuarantineExtension);
        _ = engine.AddSourceFile("c.txt", [3]);
        engine.FileSystem.Fault = FailPackWrites;

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.UpdateAsync());

        Assert.Equal(
            new[] { healthy, setAside }.Order(StringComparer.Ordinal),
            engine.FileSystem.FileNamesIn(EngineHarness.ChunksPath)
        );
    }

    [Fact]
    internal async Task AnUnexpectedFailureStopsTheUpdate()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        _ = engine.AddSourceFile("b.txt", [2]);
        var packs = engine.PackFiles();
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.OpenRead && path.EndsWith("b.txt", StringComparison.Ordinal) ? new InvalidOperationException("boom") : null;

        var result = await engine.UpdateAsync();

        MessageAssert.Equal([MessageAssert.Message(MessageCode.UnexpectedErrorFormat, "boom")], result.Errors);
        Assert.Equal(packs, engine.PackFiles());
    }

    [Fact]
    internal void TheFoldersOfAnUpdatedManifestAreTheEmptyOnesFoundPlusThoseHiddenByUnreadableFolders()
    {
        var snapshot = new SourceSnapshot([], ["new-empty", "now-full"], ["locked"], [], [], [], [], [], []);
        ChunkManifestFileEntry[] entries =
        [
            new("now-full/deep/file.txt", [], InMemoryFileSystem.DefaultWriteTime),
            new("now-full/deep/other.txt", [], InMemoryFileSystem.DefaultWriteTime),
            new("now-full/sibling.txt", [], InMemoryFileSystem.DefaultWriteTime),
            new("locked/kept/file.txt", [], InMemoryFileSystem.DefaultWriteTime),
        ];

        var directories = BackupWriter.MergeDirectories(
            snapshot,
            ["gone", "locked/empty", "locked/kept", "locked/kept/inner"],
            entries,
            []
        );

        Assert.Equal(["locked/empty", "locked/kept/inner", "new-empty"], directories);
    }

    [Fact]
    internal void FoldersSomethingWasLeftOutOfAreRecordedUnlessAnotherRecordedPathRecreatesThem()
    {
        var snapshot = new SourceSnapshot([], ["with-empty/empty"], [], [], [], [], [], ["alone", "with-empty", "with-file"], []);

        var directories = BackupWriter.MergeDirectories(
            snapshot,
            null,
            [new("with-file/file.txt", [], InMemoryFileSystem.DefaultWriteTime)],
            ["failed/deep/file.txt", "with-file/failed.txt", "root.txt"]
        );

        Assert.Equal(["alone", "failed/deep", "with-empty/empty"], directories);
    }

    [Fact]
    internal async Task AFolderWhoseContentsWereAllLeftOutIsRecordedByACreateAndAnUpdate()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("kept/file.txt", [1]);
        engine.FileSystem.MarkInaccessible(engine.FileSystem.AddDirectory(EngineHarness.SourceFile("kept/locked")));
        engine.FileSystem.MarkInaccessible(engine.FileSystem.AddDirectory(EngineHarness.SourceFile("holder/locked")));
        var failing = engine.AddSourceFile("failing/file.txt", [2]);
        engine.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.OpenRead && path == failing ? new UnauthorizedAccessException() : null;

        Assert.True((await engine.CreateAsync()).IsSuccess);
        var created = await engine.ReadManifestAsync();
        Assert.True((await engine.UpdateAsync()).IsSuccess);
        var updated = await engine.ReadManifestAsync();

        Assert.Equal(["failing", "holder"], created.Directories);
        Assert.Equal(["failing", "holder"], updated.Directories);
    }

    [Fact]
    internal void AnUpdateWithoutEmptyFoldersRecordsNone()
    {
        var snapshot = new SourceSnapshot([], [], [], [], [], [], [], [], []);

        Assert.Empty(BackupWriter.MergeDirectories(snapshot, null, [], []));
        Assert.Empty(BackupWriter.MergeDirectories(snapshot, ["previously-empty"], [], []));
    }

    private static string AddLeftoverPack(EngineHarness engine, string suffix = "")
    {
        var name = BackupLayout.NewPackName() + BackupConstants.AppFileExtension + suffix;
        _ = engine.FileSystem.AddFile(Path.Join(EngineHarness.ChunksPath, name), [9]);
        return name;
    }

    private static IOException? FailPackWrites(FileOperation operation, string path)
    {
        return operation is FileOperation.Write && BackupLayout.IsPackFileName(Path.GetFileName(path))
            ? new IOException("disk full")
            : null;
    }

    private static void EmptyTheSourceWhenReading(EngineHarness engine, string file)
    {
        engine.FileSystem.Fault = (operation, path) =>
        {
            if (operation is not FileOperation.OpenRead || path != file)
            {
                return null;
            }

            foreach (var name in engine.FileSystem.FileNamesIn(EngineHarness.SourcePath))
            {
                engine.FileSystem.DeleteFile(Path.Join(EngineHarness.SourcePath, name));
            }

            return new IOException("The device is not connected.");
        };
    }

    private static async Task<EngineHarness> CreatedAsync(params (string Path, byte[] Content)[] files)
    {
        var engine = new EngineHarness();

        foreach (var (path, content) in files)
        {
            _ = engine.AddSourceFile(path, content);
        }

        Assert.True((await engine.CreateAsync()).IsSuccess);
        return engine;
    }
}
