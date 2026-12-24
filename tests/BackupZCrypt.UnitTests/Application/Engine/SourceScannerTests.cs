using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="SourceScanner"/> and the <see cref="SourceSnapshot"/> it produces.
/// </summary>
public sealed class SourceScannerTests
{
    private static readonly string Source = TestPaths.Combine("source");

    private static readonly DateTime Time = new(2023, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    [Fact]
    internal async Task AMissingSourceYieldsNoSnapshot()
    {
        var fileSystem = new InMemoryFileSystem();

        Assert.Null(await SourceScanner.ScanAsync(fileSystem, Source, TestContext.Current.CancellationToken));
    }

    [Fact]
    internal async Task ASourceThatCannotBeListedPropagatesTheFailure()
    {
        var fileSystem = new InMemoryFileSystem();
        fileSystem.MarkInaccessible(fileSystem.AddDirectory(Source));

        _ = await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => SourceScanner.ScanAsync(fileSystem, Source, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task FilesAreOrderedByManifestPathWithTheirListedSizeAndTime()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "b.txt"), new byte[2], Time);
        _ = fileSystem.AddFile(Path.Join(Source, "a", "z.txt"), new byte[3], Time.AddDays(1));
        _ = fileSystem.AddFile(Path.Join(Source, "A.txt"), new byte[1], Time);

        var snapshot = await ScanAsync(fileSystem);

        Assert.Equal(
            [
                new SourceFile(Path.Join(Source, "A.txt"), "A.txt", "A.txt", 1, Time),
                new SourceFile(Path.Join(Source, "a", "z.txt"), "a/z.txt", Path.Join("a", "z.txt"), 3, Time.AddDays(1)),
                new SourceFile(Path.Join(Source, "b.txt"), "b.txt", "b.txt", 2, Time),
            ],
            snapshot.Files
        );
        Assert.Empty(snapshot.Errors);
        Assert.Equal(6, snapshot.TotalLength);
    }

    [Fact]
    internal async Task NamesThatOnlyDifferInUnicodeFormKeepOneFileAndReportTheOther()
    {
        var fileSystem = new InMemoryFileSystem();
        var composed = fileSystem.AddFile(Path.Join(Source, "café.txt"), [1]);
        var decomposed = fileSystem.AddFile(Path.Join(Source, "cafe\u0301.txt"), [2]);

        var snapshot = await ScanAsync(fileSystem);

        var kept = Assert.Single(snapshot.Files);
        Assert.Equal(decomposed, kept.FullPath);
        Assert.Equal("café.txt", kept.RelativePath);
        Assert.Equal([new NameCollision("café.txt", "cafe\u0301.txt")], snapshot.Collisions);
        MessageAssert.Equal(
            [MessageAssert.Message(MessageCode.NameCollisionFormat, "café.txt", "cafe\u0301.txt")],
            snapshot.Errors
        );
        Assert.NotEqual(composed, kept.FullPath);
    }

    [Fact]
    internal async Task EmptyFoldersAreRecordedOnceInManifestFormAndInOrder()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Path.Join(Source, "z-empty"));
        _ = fileSystem.AddDirectory(Path.Join(Source, "a", "inner"));
        _ = fileSystem.AddDirectory(Path.Join(Source, "café"));
        _ = fileSystem.AddDirectory(Path.Join(Source, "cafe\u0301"));
        _ = fileSystem.AddFile(Path.Join(Source, "a", "file.txt"), [1]);

        var snapshot = await ScanAsync(fileSystem);

        Assert.Equal(["a/inner", "café", "z-empty"], snapshot.EmptyDirectories);
        Assert.Empty(snapshot.IncompleteDirectories);
    }

    [Fact]
    internal async Task FoldersThatCannotBeReadAreListedAndReportedInOrder()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "ok.txt"), [1]);
        fileSystem.MarkInaccessible(fileSystem.AddDirectory(Path.Join(Source, "z")));
        fileSystem.MarkInaccessible(fileSystem.AddDirectory(Path.Join(Source, "a", "b")));

        var snapshot = await ScanAsync(fileSystem);

        var denied = MessageAssert.Message(MessageCode.ReasonAccessDenied);
        Assert.Equal([Path.Join("a", "b"), "z"], snapshot.InaccessibleDirectories);
        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.InaccessibleFolderFormat, Path.Join("a", "b"), denied),
                MessageAssert.Message(MessageCode.InaccessibleFolderFormat, "z", denied),
            ],
            snapshot.Errors
        );
    }

    [Fact]
    internal async Task LinksAreListedInOrderAndNeverFollowed()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "ok.txt"), [1]);
        fileSystem.MarkReparsePoint(fileSystem.AddFile(Path.Join(Source, "z-link.txt"), [1]));
        fileSystem.MarkReparsePoint(fileSystem.AddDirectory(Path.Join(Source, "a-junction")));
        _ = fileSystem.AddFile(Path.Join(Source, "a-junction", "inside.txt"), [1]);

        var snapshot = await ScanAsync(fileSystem);

        Assert.Equal(["a-junction", "z-link.txt"], snapshot.SkippedLinks);
        Assert.Equal(["ok.txt"], snapshot.Files.Select(static file => file.RelativePath));
        MessageAssert.Equal(
            MessageAssert.Message(MessageCode.SourceLinksSkippedFormat, 2, PathSample.Of(["a-junction", "z-link.txt"])),
            snapshot.LinksWarning!
        );
    }

    [Fact]
    internal async Task NoLinksMeansNoLinksWarning()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "ok.txt"), [1]);

        Assert.Null((await ScanAsync(fileSystem)).LinksWarning);
    }

    [Fact]
    internal async Task EntriesAManifestCannotRecordAreReportedAfterTheFoldersAndBeforeTheCollisions()
    {
        var scan = Substitute.For<IDirectoryScanService>();
        _ = scan.ScanDirectoryAsync(Source, Arg.Any<CancellationToken>()).Returns(
            new DirectoryScan(
                [
                    new ScannedFile(Path.Join(Source, "z.txt"), 1, Time),
                    new ScannedFile(Path.Join(TestPaths.Root, "outside.txt"), 1, Time),
                    new ScannedFile(Source, 1, Time),
                    new ScannedFile(Path.Join(Source, "café"), 1, Time),
                    new ScannedFile(Path.Join(Source, "cafe\u0301"), 1, Time),
                ],
                [Path.Join(TestPaths.Root, "elsewhere")],
                [new InaccessibleDirectory(Path.Join(Source, "locked"), new IOException("bad sector"))],
                []
            )
        );

        var snapshot = await SourceScanner.ScanAsync(scan, Source, TestContext.Current.CancellationToken);

        Assert.NotNull(snapshot);
        Assert.Equal([".", Path.Join("..", "outside.txt")], snapshot.UnsupportedNames);
        Assert.Equal([Path.Join("..", "elsewhere")], snapshot.UnsupportedDirectories);
        Assert.Empty(snapshot.EmptyDirectories);
        Assert.Empty(snapshot.IncompleteDirectories);
        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.InaccessibleFolderFormat,
                    "locked",
                    MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "bad sector")
                ),
                MessageAssert.Message(MessageCode.FileBackupErrorFormat, ".", MessageAssert.Message(MessageCode.ReasonNameNotSupported)),
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    Path.Join("..", "outside.txt"),
                    MessageAssert.Message(MessageCode.ReasonNameNotSupported)
                ),
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    Path.Join("..", "elsewhere"),
                    MessageAssert.Message(MessageCode.ReasonNameNotSupported)
                ),
                MessageAssert.Message(MessageCode.NameCollisionFormat, "café", "cafe\u0301"),
            ],
            snapshot.Errors
        );
        Assert.Equal(["café", "z.txt"], snapshot.Files.Select(static file => file.RelativePath));
    }

    [Fact]
    internal async Task ABackslashInAUnixFileNameCannotBeRecorded()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows file names cannot hold a backslash.");
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "back\\slash.txt"), [1]);

        var snapshot = await ScanAsync(fileSystem);

        Assert.Empty(snapshot.Files);
        Assert.Equal(["back\\slash.txt"], snapshot.UnsupportedNames);
    }

    [Fact]
    internal async Task ANameThatIsNotValidUnicodeIsReportedInsteadOfFailingTheWalk()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "ok.txt"), [1]);
        _ = fileSystem.AddFile(Path.Join(Source, "bad\ud800.txt"), [1]);

        var snapshot = await ScanAsync(fileSystem);

        Assert.Equal(["ok.txt"], snapshot.Files.Select(static file => file.RelativePath));
        Assert.Equal(["bad\ud800.txt"], snapshot.UnsupportedNames);
    }

    [Fact]
    internal async Task NamesWindowsAltersAreReportedExactlyAsListedInsteadOfAsTheEntryTheyWouldReach()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows drops the spaces and dots a path ends with.");
        IDirectoryScanService scan = Substitute.For<IDirectoryScanService>();
        _ = scan.ScanDirectoryAsync(Source, Arg.Any<CancellationToken>()).Returns(
            new DirectoryScan(
                [
                    new ScannedFile(Path.Join(Source, "dot"), 1, Time),
                    new ScannedFile(Path.Join(Source, "dot."), 1, Time),
                    new ScannedFile(Path.Join(Source, "inner", "space.txt "), 1, Time),
                ],
                [],
                [new InaccessibleDirectory(Path.Join(Source, "folder "), new UnreachableNameException())],
                []
            )
        );

        SourceSnapshot? snapshot = await SourceScanner.ScanAsync(scan, Source, TestContext.Current.CancellationToken);

        Assert.NotNull(snapshot);
        Assert.Equal(["dot"], snapshot.Files.Select(static file => file.RelativePath));
        Assert.Equal(["dot.", Path.Join("inner", "space.txt ")], snapshot.UnsupportedNames);
        Assert.Equal(["folder "], snapshot.InaccessibleDirectories);
        Assert.Empty(snapshot.Collisions);
        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.InaccessibleFolderFormat,
                    "folder ",
                    MessageAssert.Message(MessageCode.ReasonNameNotSupported)
                ),
                MessageAssert.Message(MessageCode.FileBackupErrorFormat, "dot.", MessageAssert.Message(MessageCode.ReasonNameNotSupported)),
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    Path.Join("inner", "space.txt "),
                    MessageAssert.Message(MessageCode.ReasonNameNotSupported)
                ),
            ],
            snapshot.Errors
        );
    }

    [Theory]
    [InlineData("dot.", true)]
    [InlineData("inner/space.txt ", true)]
    [InlineData("locked/file.txt", true)]
    [InlineData("dot", false)]
    [InlineData("deleted.txt", false)]
    internal void AFileLeftOutBecauseOfItsNameMayStillExist(string manifestPath, bool expected)
    {
        SourceSnapshot snapshot = Snapshot(
            inaccessible: ["locked"],
            unsupported: ["bad\ud800.txt", "dot.", Path.Join("inner", "space.txt ")]
        );

        Assert.Equal(expected, snapshot.MayStillExist(manifestPath));
        _ = Assert.Throws<ArgumentNullException>(() => snapshot.MayStillExist(null!));
    }

    [Fact]
    internal async Task AnEmptyFolderWhoseNameIsNotValidUnicodeIsReportedApartFromTheFiles()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "ok.txt"), [1]);
        _ = fileSystem.AddDirectory(Path.Join(Source, "bad\ud800"));

        var snapshot = await ScanAsync(fileSystem);

        Assert.Empty(snapshot.EmptyDirectories);
        Assert.Empty(snapshot.UnsupportedNames);
        Assert.Equal(["bad\ud800"], snapshot.UnsupportedDirectories);
        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.FileBackupErrorFormat,
                    "bad\ud800",
                    MessageAssert.Message(MessageCode.ReasonNameNotSupported)
                ),
            ],
            snapshot.Errors
        );
    }

    [Fact]
    internal async Task TheNearestRecordableFolderAboveEveryEntryLeftOutIsListed()
    {
        var fileSystem = new InMemoryFileSystem();
        fileSystem.MarkInaccessible(fileSystem.AddDirectory(Path.Join(Source, "locked")));
        fileSystem.MarkInaccessible(fileSystem.AddDirectory(Path.Join(Source, "holder", "locked-a")));
        fileSystem.MarkInaccessible(fileSystem.AddDirectory(Path.Join(Source, "holder", "locked-b")));
        _ = fileSystem.AddFile(Path.Join(Source, "files", "bad\ud800.txt"), [1]);
        _ = fileSystem.AddDirectory(Path.Join(Source, "folders", "bad\ud800"));
        _ = fileSystem.AddFile(Path.Join(Source, "deep", "er", "bad\ud800", "file.txt"), [1]);

        var snapshot = await ScanAsync(fileSystem);

        Assert.Equal(["deep/er", "files", "folders", "holder"], snapshot.IncompleteDirectories.Order(StringComparer.Ordinal));
        Assert.Empty(snapshot.EmptyDirectories);
    }

    [Fact]
    internal async Task CancellationStopsTheWalk()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "ok.txt"), [1]);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => SourceScanner.ScanAsync(fileSystem, Source, cancellation.Token)
        );
    }

    [Fact]
    internal async Task AnIoFailureOfTheSourceItselfPropagates()
    {
        var scan = Substitute.For<IDirectoryScanService>();
        _ = scan.ScanDirectoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("gone"));

        _ = await Assert.ThrowsAsync<IOException>(() => SourceScanner.ScanAsync(scan, Source, TestContext.Current.CancellationToken));
    }

    [Fact]
    internal void TheTotalLengthSaturatesAndIgnoresNegativeSizes()
    {
        var snapshot = Snapshot(
            files:
            [
                new SourceFile("a", "a", "a", long.MaxValue - 1),
                new SourceFile("b", "b", "b", -100),
                new SourceFile("c", "c", "c", 5),
            ]
        );

        Assert.Equal(long.MaxValue, snapshot.TotalLength);
        Assert.Equal(5, Snapshot(files: [new SourceFile("b", "b", "b", -100), new SourceFile("c", "c", "c", 5)]).TotalLength);
    }

    [Theory]
    [InlineData("locked/file.txt", true)]
    [InlineData("locked/deeper/file.txt", true)]
    [InlineData("locked", false)]
    [InlineData("locked-sibling/file.txt", false)]
    [InlineData("other/locked/file.txt", false)]
    [InlineData("a/b/file.txt", true)]
    [InlineData("a/file.txt", false)]
    internal void APathBelowAnUnreadableFolderSaysNothingAboutWhetherItStillExists(string manifestPath, bool expected)
    {
        var snapshot = Snapshot(inaccessible: ["locked", Path.Join("a", "b")]);

        Assert.Equal(expected, snapshot.IsInsideInaccessibleDirectory(manifestPath));
    }

    [Fact]
    internal void AnUnreadableFolderMatchesWithoutCaseExactlyWherePathsIgnoreCase()
    {
        var snapshot = Snapshot(inaccessible: ["Locked"]);

        Assert.Equal(
            PathNormalizationHelper.PathComparer is StringComparison.OrdinalIgnoreCase,
            snapshot.IsInsideInaccessibleDirectory("locked/file.txt")
        );
        _ = Assert.Throws<ArgumentNullException>(() => snapshot.IsInsideInaccessibleDirectory(null!));
    }

    [Fact]
    internal void AnUnreadableFolderWhoseNameIsNotValidUnicodeHoldsNoRecordedPath()
    {
        var snapshot = Snapshot(inaccessible: ["bad\ud800", "locked"]);

        Assert.True(snapshot.IsInsideInaccessibleDirectory("locked/file.txt"));
        Assert.False(snapshot.IsInsideInaccessibleDirectory("other/file.txt"));
    }

    private static async Task<SourceSnapshot> ScanAsync(InMemoryFileSystem fileSystem)
    {
        var snapshot = await SourceScanner.ScanAsync(fileSystem, Source, TestContext.Current.CancellationToken);
        Assert.NotNull(snapshot);
        return snapshot;
    }

    private static SourceSnapshot Snapshot(
        IReadOnlyList<SourceFile>? files = null,
        IReadOnlyList<string>? inaccessible = null,
        IReadOnlyList<string>? unsupported = null
    )
    {
        return new SourceSnapshot(files ?? [], [], inaccessible ?? [], [], [], unsupported ?? [], [], [], []);
    }
}
