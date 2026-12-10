using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Test.Common;

using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NSubstitute.ReturnsExtensions;

namespace BackupZCrypt.Test.Unit.Application.Backup;

/// <summary>
/// Unit tests for the backup request validator's blocking errors and advisory warnings.
/// </summary>
/// <remarks>
/// Blocking errors stop a request, so they are asserted exactly. Warnings are only advisory and the
/// orchestrator does not guard the call that produces them, so every probe the warning sweep makes has to
/// degrade into "no warning" rather than let an exception escape as an unhandled crash. Several warning
/// tests therefore hand the substituted password service a password it rates as weak: the weak-password
/// warning still arriving is what proves the sweep ran to the end instead of being cut short by a failing
/// probe.
/// </remarks>
public sealed class BackupRequestValidatorTests
{
    /// <summary>
    /// Identifies the validated operation a request asks for, for theories that run against each.
    /// </summary>
    internal enum ValidatedOperation
    {
        /// <summary>
        /// Creates a new archive.
        /// </summary>
        Create,

        /// <summary>
        /// Updates an existing archive.
        /// </summary>
        Update,

        /// <summary>
        /// Restores an existing archive.
        /// </summary>
        Restore,
    }

    /// <summary>
    /// The message the simulated I/O failure carries while the source is listed. It is a single
    /// constant because the validator has to pass it through untouched as the error's only format
    /// argument, so the thrown message and the expected argument can never drift apart.
    /// </summary>
    private const string SourceIoFailureMessage = "drive fell over";

    /// <summary>
    /// The rooted source path the requests point at. Nothing is created on disk because the file
    /// system is substituted, but the path must be absolute to survive path normalization.
    /// </summary>
    private static readonly string SourceDir = Path.GetFullPath(
        Path.Join(Path.GetTempPath(), "bzc-validator-src")
    );

    /// <summary>
    /// The rooted destination path the requests point at, kept distinct from <see cref="SourceDir"/>
    /// so overlap checks only fire when a test asks for it.
    /// </summary>
    private static readonly string DestinationDir = Path.GetFullPath(
        Path.Join(Path.GetTempPath(), "bzc-validator-dst")
    );

    /// <summary>
    /// The format arguments the I/O arm of the source listing failure is allowed to carry: the raw
    /// exception message and nothing else.
    /// </summary>
    /// <remarks>
    /// The array lives in a field rather than inline in the case list because a constant array written
    /// straight into an argument is what CA1861 asks to be hoisted.
    /// </remarks>
    private static readonly object[] SourceIoFailureArgs = ["ReasonIoErrorFormat(" + SourceIoFailureMessage + ")"];

    /// <summary>
    /// The only containment error a destination nested inside the source may produce, hoisted out of
    /// the case list for the same CA1861 reason as <see cref="SourceIoFailureArgs"/>.
    /// </summary>
    private static readonly MessageCode[] DestinationInsideSourceOnly =
        [MessageCode.DestinationInsideSource];

    /// <summary>
    /// The only containment error a source nested inside the destination may produce, hoisted out of
    /// the case list for the same CA1861 reason as <see cref="SourceIoFailureArgs"/>.
    /// </summary>
    private static readonly MessageCode[] SourceInsideDestinationOnly =
        [MessageCode.SourceInsideDestination];

    /// <summary>
    /// The volume root containing <see cref="SourceDir"/> — <c>C:\</c> on Windows, <c>/</c> elsewhere.
    /// </summary>
    private static readonly string VolumeRoot = Path.GetPathRoot(SourceDir)!;

    /// <summary>
    /// The substituted file system the validator probes for path existence, for the destination file
    /// listings, and for the file sizes behind the free-space estimate.
    /// </summary>
    private readonly IFileOperationsService fileOperations =
        Substitute.For<IFileOperationsService>();

    /// <summary>
    /// The substituted directory walker that supplies the source tree the validator inspects.
    /// </summary>
    private readonly IDirectoryScanService directoryScan = Substitute.For<IDirectoryScanService>();

    /// <summary>
    /// The substituted storage service the validator queries for the destination drive root, that
    /// drive's readiness, and its available free space.
    /// </summary>
    private readonly ISystemStorageService systemStorage = Substitute.For<ISystemStorageService>();

    /// <summary>
    /// The substituted password service that supplies the strength analysis behind weak-password warnings.
    /// </summary>
    private readonly IPasswordService passwordService = Substitute.For<IPasswordService>();

    /// <summary>
    /// The catalog of algorithms the validator accepts, offering every algorithm unless a test narrows it.
    /// </summary>
    private IAlgorithmCatalog algorithmCatalog = AlgorithmCatalogs.Every();

    /// <summary>
    /// Supplies the exception thrown while listing the source, the error code it must map to, and the
    /// format arguments that message is allowed to carry.
    /// </summary>
    /// <remarks>
    /// The permission-denied arm carries no arguments at all, so the raw .NET message — which embeds the
    /// full path on Windows — never reaches the user-facing dialog.
    /// </remarks>
    /// <returns>One case per catch arm of the source listing block.</returns>
    public static TheoryData<Exception, MessageCode, object[]> SourceListingFailureCases()
    {
        return new()
        {
            {
                new UnauthorizedAccessException("denied"),
                MessageCode.SourceAccessDenied,
                Array.Empty<object>()
            },
            {
                new IOException(SourceIoFailureMessage),
                MessageCode.SourceAccessErrorFormat,
                SourceIoFailureArgs
            },
        };
    }

    /// <summary>
    /// Supplies source and destination pairs together with the containment errors they must produce,
    /// including a sibling pair that shares a name prefix and must produce none.
    /// </summary>
    /// <returns>One case per containment outcome.</returns>
    public static TheoryData<string, string, MessageCode[]> OverlappingPathCases()
    {
        return new()
        {
            { SourceDir, Path.Join(SourceDir, "backup"), DestinationInsideSourceOnly },
            { Path.Join(DestinationDir, "data"), DestinationDir, SourceInsideDestinationOnly },
            { SourceDir, SourceDir + "-backup", Array.Empty<MessageCode>() },
            { SourceDir, VolumeRoot, SourceInsideDestinationOnly },
            { VolumeRoot, SourceDir, DestinationInsideSourceOnly },
        };
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupRequestValidatorTests"/> class, making the
    /// substituted file system list folders as empty.
    /// </summary>
    public BackupRequestValidatorTests()
    {
        _ = this.fileOperations.GetDirectoryEntryNames(Arg.Any<string>()).Returns([]);
    }

    /// <summary>
    /// Creates a validator wired to the substituted file, directory scan, storage, and password
    /// services and to the algorithm catalog.
    /// </summary>
    /// <returns>The system under test.</returns>
    private BackupRequestValidator CreateSut()
    {
        return new(
            this.fileOperations,
            this.directoryScan,
            this.systemStorage,
            this.passwordService,
            this.algorithmCatalog
        );
    }

    /// <summary>
    /// Renders message arguments for comparison, writing a nested reason as its code followed by its
    /// own arguments in parentheses.
    /// </summary>
    /// <param name="args">The arguments of a message.</param>
    /// <returns>One rendered value per argument.</returns>
    private static object[] Render(IReadOnlyList<object> args)
    {
        return
        [
            .. args.Select(static arg =>
                arg is LocalizableMessage nested
                    ? $"{nested.Code}({string.Join(",", nested.Args)})"
                    : arg
            ),
        ];
    }

    /// <summary>
    /// Builds the walk of a source folder holding exactly the given files and nothing else.
    /// </summary>
    /// <param name="files">The full paths of the files the walk finds.</param>
    /// <returns>The walk result.</returns>
    private static DirectoryScan Scan(params string[] files)
    {
        return ScanWithSizes([.. files.Select(static file => (file, 0L))]);
    }

    /// <summary>
    /// Builds the walk of a source folder holding exactly the given files, with the sizes the
    /// directory listing reported for them.
    /// </summary>
    /// <param name="files">The full paths of the files the walk finds and their listed sizes.</param>
    /// <returns>The walk result.</returns>
    private static DirectoryScan ScanWithSizes(params (string Path, long Length)[] files)
    {
        return new DirectoryScan(
            [.. files.Select(static file => new ScannedFile(file.Path, file.Length, DateTime.UnixEpoch))],
            [],
            [],
            []
        );
    }

    /// <summary>
    /// Builds a request whose fields are each individually valid, so a test only varies the one it
    /// exercises. Whether validation actually reports nothing still depends on the substitute setup.
    /// </summary>
    /// <param name="source">The source path to validate.</param>
    /// <param name="destination">The destination path to validate.</param>
    /// <param name="password">The password, also used as the confirmation so the two always match.</param>
    /// <param name="operation">The operation the request asks for.</param>
    /// <returns>A request of the operation's type, AEGIS-256 plus Argon2id for a create.</returns>
    private static BackupRequest ValidRequest(
        string source,
        string destination,
        string password = "Str0ng-Passw0rd!",
        ValidatedOperation operation = ValidatedOperation.Create
    )
    {
        return operation switch
        {
            ValidatedOperation.Create => new CreateBackupRequest(
                source,
                destination,
                password,
                password,
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id
            ),
            ValidatedOperation.Update => new UpdateBackupRequest(source, destination, password),
            _ => new RestoreBackupRequest(source, destination, password),
        };
    }

    /// <summary>
    /// Projects validation messages down to their codes so assertions ignore format arguments.
    /// </summary>
    /// <param name="messages">The errors or warnings returned by the validator.</param>
    /// <returns>The code of each message, in the order reported.</returns>
    private static List<MessageCode> Codes(IReadOnlyList<LocalizableMessage> messages)
    {
        return [.. messages.Select(m => m.Code)];
    }

    /// <summary>
    /// Builds a path no platform can resolve to an absolute form: a relative one, longer than
    /// Windows can address.
    /// </summary>
    /// <returns>A raw path that fails normalization.</returns>
    private static string UnnormalizablePath()
    {
        return new string('a', 300_000);
    }

    /// <summary>
    /// Builds a create whose fields are each valid, asking for the breach check unless told otherwise.
    /// </summary>
    /// <param name="checkPasswordBreach">Whether the request asks for the breach check.</param>
    /// <param name="confirmPassword">The confirmation, which matches the password unless a test changes it.</param>
    /// <returns>The create request.</returns>
    private static CreateBackupRequest BreachCheckedCreate(
        bool checkPasswordBreach = true,
        string confirmPassword = "Str0ng-Passw0rd!"
    )
    {
        return new CreateBackupRequest(
            SourceDir,
            DestinationDir,
            "Str0ng-Passw0rd!",
            confirmPassword,
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            CheckPasswordBreach: checkPasswordBreach
        );
    }

    /// <summary>
    /// Makes the substitutes describe a source folder holding one file, a destination with no drive to
    /// probe, and a strong password, so a create raises no error or warning of its own and only the
    /// breach check is left to report anything.
    /// </summary>
    private void ArrangeCreateWithNothingToReport()
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);
        _ = this.passwordService.AnalyzePasswordStrength(Arg.Any<string>()).Returns(PasswordStrength.Strong);
    }

    /// <summary>
    /// Supplies the failures of the breach service that are not a cancellation the caller asked for.
    /// </summary>
    /// <returns>One case per kind of failure.</returns>
    public static TheoryData<Exception> BreachServiceFailureCases()
    {
        return new()
        {
            new HttpRequestException("no route to host"),
            new TaskCanceledException("the request timed out"),
            new InvalidOperationException("unexpected"),
        };
    }

    [Fact]
    internal async Task TakeSourceSnapshot_AfterAnalyzingACreate_HandsOverTheWalkOfThatRequestOnceAndOnlyAtThatPath()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        var sut = this.CreateSut();
        var request = ValidRequest(SourceDir, DestinationDir);
        var sourcePath = PathNormalizationHelper.TryNormalize(SourceDir, out _)!;

        var beforeAnalysis = sut.TakeSourceSnapshot(request, sourcePath);
        _ = await sut.AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);
        var ofAnotherRequest = sut.TakeSourceSnapshot(ValidRequest(SourceDir, DestinationDir), sourcePath);
        var taken = sut.TakeSourceSnapshot(request, sourcePath);
        var takenAgain = sut.TakeSourceSnapshot(request, sourcePath);
        _ = await sut.AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);
        var atAnotherPath = sut.TakeSourceSnapshot(request, sourcePath + "-elsewhere");

        Assert.Multiple(
            () => Assert.Null(beforeAnalysis),
            () => Assert.Null(ofAnotherRequest),
            () => Assert.Equal("a.txt", Assert.Single(taken!.Files).RelativePath),
            () => Assert.Null(takenAgain),
            () => Assert.Null(atAnotherPath),
            () => Assert.Throws<ArgumentNullException>(() => sut.TakeSourceSnapshot(null!, sourcePath))
        );
        _ = await this.directoryScan.Received(2).ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task AnalyzeErrors_EmptySourcePath_ReportsSourcePathEmpty()
    {
        var request = ValidRequest(string.Empty, DestinationDir);
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(MessageCode.SourcePathEmpty, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_SourceNeitherFileNorDirectory_ReportsNotExist()
    {
        _ = this.fileOperations.FileExists(SourceDir).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(false);
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var request = ValidRequest(SourceDir, DestinationDir);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(MessageCode.SourcePathNotExistFormat, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_EmptyPassword_ReportsPasswordRequired()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var request = ValidRequest(SourceDir, DestinationDir, password: string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(MessageCode.PasswordRequired, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_ShortPassword_ReportsPasswordTooShort()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var request = ValidRequest(SourceDir, DestinationDir, password: "Ab1!xyz");

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(MessageCode.PasswordTooShort, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_PasswordMismatch_ReportsMismatch()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var request = new CreateBackupRequest(
            SourceDir,
            DestinationDir,
            "Str0ng-Passw0rd!",
            "Different-Passw0rd!",
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id
        );

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(MessageCode.PasswordMismatch, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_SourceEqualsDestinationDirectory_ReportsSameDirectory()
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var request = ValidRequest(SourceDir, SourceDir);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(MessageCode.SourceDestinationSameDirectory, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_FullyValidRequest_ReturnsEmpty()
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(false);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));

        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns("C:\\");
        _ = this.systemStorage.IsDriveReady("C:\\").Returns(true);

        var request = ValidRequest(SourceDir, DestinationDir);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task AnalyzeWarnings_WeakPassword_ReportsWeakPasswordWarning()
    {
        _ = this.fileOperations.DirectoryExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Weak);

        var request = ValidRequest(SourceDir, DestinationDir);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(MessageCode.WeakPasswordWarning, Codes(warnings));
    }

    [Fact]
    internal async Task AnalyzeWarnings_StrongPassword_DoesNotReportWeakPasswordWarning()
    {
        _ = this.fileOperations.DirectoryExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var request = ValidRequest(SourceDir, DestinationDir);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(MessageCode.WeakPasswordWarning, Codes(warnings));
    }

    [Theory]
    [InlineData(PasswordStrength.VeryWeak, true)]
    [InlineData(PasswordStrength.Weak, true)]
    [InlineData(PasswordStrength.Fair, true)]
    [InlineData(PasswordStrength.Good, false)]
    [InlineData(PasswordStrength.Strong, false)]
    internal async Task AnalyzeWarnings_WeakPasswordWarning_CutsAtTheGoodRating(
        PasswordStrength strength,
        bool expectWarning
    )
    {
        _ = this.fileOperations.DirectoryExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(strength);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        Assert.Equal(expectWarning, Codes(warnings).Contains(MessageCode.WeakPasswordWarning));
    }

    [Fact]
    internal async Task AnalyzeWarnings_InsufficientDiskSpace_ReportsLowDiskSpace()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(false);
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);

        var sourceFile = Path.Join(SourceDir, "big.bin");
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(ScanWithSizes((sourceFile, 1_000_000L)));

        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns("C:\\");
        _ = this.systemStorage.IsDriveReady("C:\\").Returns(true);
        _ = this.systemStorage.GetAvailableFreeSpace("C:\\").Returns(500_000L);

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var request = ValidRequest(SourceDir, DestinationDir);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        var lowSpace = Assert.Single(warnings, static w => w.Code is MessageCode.LowDiskSpaceFormat);
        Assert.Equal<object>([new ByteCount(500_000), new ByteCount(1_200_000)], lowSpace.Args);
    }

    [Theory]
    [InlineData(ValidatedOperation.Create, false)]
    [InlineData(ValidatedOperation.Restore, true)]
    [InlineData(ValidatedOperation.Update, false)]
    internal async Task AnalyzeWarnings_ExistingDestinationFiles_WarnsForRestoreOnly(
        ValidatedOperation operation,
        bool expectedWarning
    )
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(false);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(true);
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations
            .GetFilesAsync(DestinationDir, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([Path.Join(DestinationDir, "existing.bin")]);

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var request = ValidRequest(SourceDir, DestinationDir, operation: operation);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        var hasWarning = Codes(warnings).Contains(MessageCode.DestinationExistingFilesFormat);
        Assert.Equal(expectedWarning, hasWarning);
    }

    /// <summary>
    /// Makes the substituted file system report a readable, non-empty source directory so a test can
    /// vary only the destination or the password without tripping a source error.
    /// </summary>
    private void StubReadableSource()
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
    }

    [Fact]
    internal async Task AnalyzeErrors_SourceIsAFile_ReportsMustBeDirectoryWithoutListingIt()
    {
        _ = this.fileOperations.FileExists(SourceDir).Returns(true);
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        Assert.Multiple(
            () => Assert.Contains(MessageCode.SourceMustBeDirectory, Codes(errors)),
            () => Assert.DoesNotContain(MessageCode.SourcePathNotExistFormat, Codes(errors))
        );

        await this.directoryScan.DidNotReceive()
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task AnalyzeErrors_SourceDirectoryHasNoFiles_ReportsSourceDirectoryEmpty()
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan());
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expectedCodes = [MessageCode.SourceDirectoryEmpty];
        Assert.Equal(expectedCodes, Codes(errors));
    }

    [Theory]
    [MemberData(nameof(SourceListingFailureCases), DisableDiscoveryEnumeration = true)]
    internal async Task AnalyzeErrors_SourceListingThrows_ReportsTheMatchingAccessError(
        Exception thrown,
        MessageCode expectedCode,
        object[] expectedArgs
    )
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .ThrowsAsync(thrown);
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expectedCodes = [expectedCode];
        Assert.Multiple(
            () => Assert.Equal(expectedCodes, Codes(errors)),
            () => Assert.Equal(expectedArgs, Render(errors[0].Args))
        );
    }

    [Fact]
    internal async Task AnalyzeErrors_EmptyDestinationPath_ReportsDestinationPathEmptyWithoutProbing()
    {
        this.StubReadableSource();

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, string.Empty),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expectedCodes = [MessageCode.DestinationPathEmpty];
        Assert.Equal(expectedCodes, Codes(errors));

        _ = this.systemStorage.DidNotReceive().GetPathRoot(Arg.Any<string>());
    }

    [Fact]
    internal async Task AnalyzeErrors_DestinationDriveNotReady_ReportsDriveNotAccessibleWithTheRoot()
    {
        var driveRoot = Path.GetPathRoot(DestinationDir)!;

        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns(driveRoot);
        _ = this.systemStorage.IsDriveReady(driveRoot).Returns(false);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expectedCodes = [MessageCode.DestinationDriveNotAccessibleFormat];
        Assert.Multiple(
            () => Assert.Equal(expectedCodes, Codes(errors)),
            () => Assert.Equal(new object[] { driveRoot }, errors[0].Args)
        );
    }

    [Fact]
    internal async Task AnalyzeErrors_DestinationRootUnknown_ReportsNothingAndSkipsTheReadinessProbe()
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).ReturnsNull();

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        Assert.Empty(errors);

        _ = this.systemStorage.DidNotReceive().IsDriveReady(Arg.Any<string>());
    }

    [Fact]
    internal async Task AnalyzeErrors_DestinationRootLookupThrows_ReportsDestinationInvalidWithMessage()
    {
        static ArgumentException RootLookupFailure(string fullPath)
        {
            return new ArgumentException($"bad root: {fullPath}", nameof(fullPath));
        }

        var lookupFailure = RootLookupFailure(DestinationDir);

        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns(_ => throw lookupFailure);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expectedCodes = [MessageCode.DestinationInvalidFormat];
        Assert.Multiple(
            () => Assert.Equal(expectedCodes, Codes(errors)),
            () => Assert.Equal(["ReasonIoErrorFormat(" + lookupFailure.Message + ")"], Render(errors[0].Args))
        );
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 2)]
    internal async Task AnalyzeErrors_UnnormalizablePath_ReportsOnePathErrorPerBadPath(
        bool sourceInvalid,
        bool destinationInvalid,
        int expectedCount
    )
    {
        var request = new CreateBackupRequest(
            sourceInvalid ? UnnormalizablePath() : SourceDir,
            destinationInvalid ? UnnormalizablePath() : DestinationDir,
            string.Empty,
            string.Empty,
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id
        );

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Equal(expectedCount, errors.Count),
            () =>
                Assert.All(
                    Codes(errors),
                    code => Assert.Equal(MessageCode.PathMustBeAbsoluteFormat, code)
                ),
            () => Assert.Single(errors[0].Args)
        );

        _ = this.fileOperations.DidNotReceive().DirectoryExists(Arg.Any<string>());
        _ = this.fileOperations.DidNotReceive().FileExists(Arg.Any<string>());
    }

    [Theory]
    [InlineData(256, false)]
    [InlineData(257, true)]
    internal async Task AnalyzeErrors_PasswordLength_ReportsTooLongOnlyBeyondTheLimit(
        int length,
        bool expectTooLong
    )
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var password = new string('x', length);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir, password: password),
                TestContext.Current.CancellationToken
            );

        Assert.Multiple(
            () => Assert.Equal(expectTooLong, Codes(errors).Contains(MessageCode.PasswordTooLong)),
            () => Assert.DoesNotContain(MessageCode.PasswordTooShort, Codes(errors))
        );
    }

    [Theory]
    [InlineData(" Str0ng-Passw0rd!", true)]
    [InlineData("Str0ng-Passw0rd! ", true)]
    [InlineData("\tStr0ng-Passw0rd!", true)]
    [InlineData("Str0ng Passw0rd!", false)]
    internal async Task AnalyzeErrors_Password_RejectsOnlySurroundingWhitespace(
        string password,
        bool expectRejected
    )
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir, password: password),
                TestContext.Current.CancellationToken
            );

        Assert.Multiple(
            () =>
                Assert.Equal(
                    expectRejected,
                    Codes(errors).Contains(MessageCode.PasswordLeadingTrailingSpaces)
                ),
            () => Assert.DoesNotContain(MessageCode.PasswordMismatch, Codes(errors))
        );
    }

    [Theory]
    [InlineData("", MessageCode.ConfirmPasswordRequired)]
    [InlineData("Different-Passw0rd!", MessageCode.PasswordMismatch)]
    internal async Task AnalyzeErrors_CreateConfirmPassword_IsEnforced(
        string confirmPassword,
        MessageCode expectedCode
    )
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var request = new CreateBackupRequest(
            SourceDir,
            DestinationDir,
            "Str0ng-Passw0rd!",
            confirmPassword,
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id
        );

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(expectedCode, Codes(errors));
    }

    [Theory]
    [MemberData(nameof(OverlappingPathCases))]
    internal async Task AnalyzeErrors_SourceAndDestinationOverlap_ReportsTheMatchingContainmentError(
        string source,
        string destination,
        MessageCode[] expectedCodes
    )
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(source).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(source, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(source, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(source, destination),
                TestContext.Current.CancellationToken
            );

        var containment = Codes(errors)
            .Where(c =>
                c is MessageCode.SourceDestinationSameDirectory
                    or MessageCode.DestinationInsideSource
                    or MessageCode.SourceInsideDestination
            )
            .ToList();

        Assert.Equal(expectedCodes, containment);
    }

    [Fact]
    internal async Task AnalyzeErrors_OverlapProbeThrows_ReportsNoContainmentErrorAtAll()
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations
            .DirectoryExists(SourceDir)
            .Returns(_ => true, _ => throw new IOException("probe failed"));
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, SourceDir),
                TestContext.Current.CancellationToken
            );

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task AnalyzeErrors_DestinationDiffersFromSourceByCaseOnly_FollowsThePlatformRule()
    {
        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(Path.Join(SourceDir, "a.txt")));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, SourceDir.ToUpperInvariant()),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expected = OperatingSystem.IsWindows()
            ? [MessageCode.SourceDestinationSameDirectory]
            : [];

        Assert.Equal(expected, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeWarnings_SourceListingThrows_ReturnsEmptyInsteadOfPropagating()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("gone"));
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData(-1L, false)]
    [InlineData(1_200_000L, false)]
    [InlineData(1_199_999L, true)]
    internal async Task AnalyzeWarnings_FreeSpace_WarnsOnlyWhenAKnownAmountFallsShort(
        long availableBytes,
        bool expectWarning
    )
    {
        var driveRoot = Path.GetPathRoot(DestinationDir)!;

        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(false);

        var sourceFile = Path.Join(SourceDir, "big.bin");
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(ScanWithSizes((sourceFile, 1_000_000L)));

        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns(driveRoot);
        _ = this.systemStorage.IsDriveReady(driveRoot).Returns(true);
        _ = this.systemStorage.GetAvailableFreeSpace(driveRoot).Returns(availableBytes);

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        Assert.Equal(expectWarning, Codes(warnings).Contains(MessageCode.LowDiskSpaceFormat));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    internal async Task AnalyzeWarnings_UnnormalizablePath_ReturnsEmptyWithoutTouchingTheFileSystem(
        bool sourceInvalid,
        bool destinationInvalid
    )
    {
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Weak);

        var request = new CreateBackupRequest(
            sourceInvalid ? UnnormalizablePath() : SourceDir,
            destinationInvalid ? UnnormalizablePath() : DestinationDir,
            "weak",
            "weak",
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id
        );

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        Assert.Empty(warnings);

        _ = this.fileOperations.DidNotReceive().DirectoryExists(Arg.Any<string>());
        _ = this.passwordService.DidNotReceive().AnalyzePasswordStrength(Arg.Any<string>());
    }

    [Fact]
    internal async Task AnalyzeWarnings_FileListedWithoutASize_CountsThatFileAsZeroAndKeepsSweeping()
    {
        var driveRoot = Path.GetPathRoot(DestinationDir)!;
        var readable = Path.Join(SourceDir, "readable.bin");
        var unreadable = Path.Join(SourceDir, "unreadable.bin");

        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(false);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(ScanWithSizes((readable, 1_000_000L), (unreadable, 0L)));

        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns(driveRoot);
        _ = this.systemStorage.IsDriveReady(driveRoot).Returns(true);
        _ = this.systemStorage.GetAvailableFreeSpace(driveRoot).Returns(1_200_000L);

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Weak);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expectedCodes = [MessageCode.WeakPasswordWarning];
        Assert.Equal(expectedCodes, Codes(warnings));
    }

    [Theory]
    [InlineData(
        true,
        TestDisplayName = "AnalyzeWarnings_DestinationDriveNotReady_SkipsTheFreeSpaceProbe"
    )]
    [InlineData(
        false,
        TestDisplayName = "AnalyzeWarnings_DestinationRootUnknown_SkipsTheFreeSpaceProbe"
    )]
    internal async Task AnalyzeWarnings_DestinationDriveUnusable_SkipsTheFreeSpaceProbe(
        bool rootKnown
    )
    {
        var sourceFile = Path.Join(SourceDir, "big.bin");
        var driveRoot = rootKnown ? Path.GetPathRoot(DestinationDir) : null;

        _ = this.fileOperations.FileExists(Arg.Any<string>()).Returns(false);
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(false);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(sourceFile));

        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns(driveRoot);
        _ = this.systemStorage.IsDriveReady(Arg.Any<string>()).Returns(false);
        _ = this.systemStorage
            .GetAvailableFreeSpace(Arg.Any<string>())
            .Returns(_ => throw new IOException("the drive is not ready"));

        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Weak);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(
                ValidRequest(SourceDir, DestinationDir),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expectedCodes = [MessageCode.WeakPasswordWarning];
        Assert.Equal(expectedCodes, Codes(warnings));
    }

    [Fact]
    internal async Task AnalyzeErrors_CreateIntoAFolderHoldingOtherFiles_IsRefusedInsteadOfWarned()
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(true);
        _ = this.fileOperations.GetDirectoryEntryNames(DestinationDir).Returns(["thesis.docx"]);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        Assert.Equal([MessageCode.DestinationNotEmpty], Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_CreateIntoAFolderHoldingABackup_IsAllowedAndWarnsItWillBeReplaced()
    {
        var chunks = Path.Join(DestinationDir, "chunks");
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(true);
        _ = this.fileOperations.DirectoryExists(chunks).Returns(true);
        _ = this.fileOperations.FileExists(Path.Join(DestinationDir, "manifest.bzc")).Returns(true);
        _ = this.fileOperations.GetDirectoryEntryNames(DestinationDir).Returns(["manifest.bzc", "chunks"]);
        _ = this.fileOperations
            .GetDirectoryEntryNames(chunks)
            .Returns([new string('a', 32) + ".bzc"]);
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var request = ValidRequest(SourceDir, DestinationDir);
        var sut = this.CreateSut();

        var errors = await sut.AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);
        var warnings = await sut.AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Empty(errors),
            () => Assert.Equal([MessageCode.DestinationContainsBackup], Codes(warnings))
        );
    }

    [Fact]
    internal async Task AnalyzeErrors_DestinationIsAFile_ReportsDestinationIsFile()
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);
        _ = this.fileOperations.FileExists(DestinationDir).Returns(true);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        Assert.Equal([MessageCode.DestinationIsFile], Codes(errors));
    }

    [Theory]
    [InlineData(ValidatedOperation.Restore)]
    [InlineData(ValidatedOperation.Update)]
    internal async Task AnalyzeErrors_OpeningAnExistingBackup_AcceptsAPasswordTheCreateRulesWouldRefuse(
        ValidatedOperation operation
    )
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(SourceDir, DestinationDir, password: " short", operation: operation),
                TestContext.Current.CancellationToken
            );

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task AnalyzeErrors_RestoreIntoAFolderThatContainsTheBackup_IsAllowed()
    {
        var backup = Path.Join(DestinationDir, "backups", "laptop");
        _ = this.fileOperations.DirectoryExists(backup).Returns(true);
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                ValidRequest(backup, DestinationDir, operation: ValidatedOperation.Restore),
                TestContext.Current.CancellationToken
            );

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task AnalyzeErrors_SourceHoldingOnlyLinks_ExplainsThatLinksAreNotBackedUp()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(new DirectoryScan([], [], [], [Path.Join(SourceDir, "linked")]));
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        Assert.Equal([MessageCode.SourceOnlyLinks], Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeWarnings_SkippedLinksAndUnreadableFolders_AreAnnouncedBeforeTheBackup()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(
                new DirectoryScan(
                    [new ScannedFile(Path.Join(SourceDir, "a.txt"), 0, DateTime.UnixEpoch)],
                    [],
                    [new InaccessibleDirectory(Path.Join(SourceDir, "secret"), new UnauthorizedAccessException())],
                    [Path.Join(SourceDir, "linked")]
                )
            );
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        Assert.Multiple(
            () =>
                Assert.Equal(
                    [MessageCode.SourceLinksSkippedFormat, MessageCode.SourceInaccessibleFoldersFormat],
                    Codes(warnings)
                ),
            () => Assert.Equal<object>([1, PathSample.Of(["linked"])], warnings[0].Args),
            () => Assert.Equal<object>([1, PathSample.Of(["secret"])], warnings[1].Args)
        );
    }

    [Fact]
    internal async Task AnalyzeErrors_CreateWithAnAlgorithmThisBuildDoesNotOffer_IsRefused()
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);
        this.algorithmCatalog = AlgorithmCatalogs.Offering(
            [EncryptionAlgorithm.Aegis256],
            [KeyDerivationAlgorithm.Argon2id],
            [CompressionMode.None]
        );

        var request = new CreateBackupRequest(
            SourceDir,
            DestinationDir,
            "Str0ng-Passw0rd!",
            "Str0ng-Passw0rd!",
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id
        );

        var errors = await this.CreateSut().AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal([MessageCode.AlgorithmNotSupported], Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_CreateWithAnUnknownAlgorithm_IsRefusedBeforeAnyKeyIsDerived()
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);

        var request = new CreateBackupRequest(
            SourceDir,
            DestinationDir,
            "Str0ng-Passw0rd!",
            "Str0ng-Passw0rd!",
            EncryptionAlgorithm.Aegis256,
            (KeyDerivationAlgorithm)7,
            (CompressionMode)9
        );

        var errors = await this.CreateSut().AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal([MessageCode.AlgorithmNotSupported], Codes(errors));
    }

    [Theory]
    [InlineData(true, MessageCode.DestinationAccessDenied)]
    [InlineData(false, null)]
    internal async Task AnalyzeErrors_CreateIntoAFolderThatCannotBeListed_ReportsOnlyADeniedListing(
        bool denied,
        MessageCode? expected
    )
    {
        this.StubReadableSource();
        _ = this.systemStorage.GetPathRoot(Arg.Any<string>()).Returns(string.Empty);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(true);
        _ = this.fileOperations
            .GetDirectoryEntryNames(DestinationDir)
            .Returns(_ => throw (denied ? new UnauthorizedAccessException("denied") : new IOException("gone")));

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        MessageCode[] expectedCodes = expected is { } code ? [code] : [];
        Assert.Equal(expectedCodes, Codes(errors));
    }

    [Fact]
    internal async Task AnalyzeErrors_SourceListingCancelled_PropagatesTheCancellation()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                this.CreateSut()
                    .AnalyzeErrorsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task AnalyzeErrors_SourceListingOutOfMemory_PropagatesInsteadOfReportingAnAccessError()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InsufficientMemoryException());

        _ = await Assert.ThrowsAsync<InsufficientMemoryException>(
            () =>
                this.CreateSut()
                    .AnalyzeErrorsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task AnalyzeWarnings_SourceListingCancelled_StopsTheSweepBeforeTheLaterChecks()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        Assert.Empty(warnings);
        _ = this.passwordService.DidNotReceive().AnalyzePasswordStrength(Arg.Any<string>());
    }

    [Fact]
    internal async Task AnalyzeWarnings_SourceListingOutOfMemory_PropagatesInsteadOfSkippingTheSweep()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InsufficientMemoryException());

        _ = await Assert.ThrowsAsync<InsufficientMemoryException>(
            () =>
                this.CreateSut()
                    .AnalyzeWarningsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task AnalyzeWarnings_CreateIntoAFolderThatCannotBeListed_SkipsTheReplacedBackupWarning()
    {
        this.StubReadableSource();
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(true);
        _ = this.fileOperations
            .GetDirectoryEntryNames(DestinationDir)
            .Returns(_ => throw new UnauthorizedAccessException("denied"));
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Weak);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        Assert.Equal([MessageCode.WeakPasswordWarning], Codes(warnings));
    }

    [Theory]
    [InlineData(ValidatedOperation.Create)]
    [InlineData(ValidatedOperation.Update)]
    internal async Task AnalyzeWarnings_NamesThatCollideOrCannotBeRecorded_AreAnnouncedBeforeTheBackup(
        ValidatedOperation operation
    )
    {
        var composed = Path.Join(SourceDir, "café.txt");
        var decomposed = Path.Join(SourceDir, "café.txt");
        var outside = Path.Join(Path.GetTempPath(), "bzc-validator-outside.txt");

        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(Scan(composed, decomposed, outside));
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(
                ValidRequest(SourceDir, DestinationDir, operation: operation),
                TestContext.Current.CancellationToken
            );

        Assert.Multiple(
            () =>
                Assert.Equal(
                    [MessageCode.SourceNameCollisionsFormat, MessageCode.SourceUnsupportedNamesFormat],
                    Codes(warnings)
                ),
            () => Assert.Equal<object>([1, PathSample.Of(["café.txt"])], warnings[0].Args),
            () =>
                Assert.Equal<object>(
                    [1, PathSample.Of([Path.GetRelativePath(SourceDir, outside)])],
                    warnings[1].Args
                )
        );
    }

    [Theory]
    [InlineData(260_000L, "FAT32", true)]
    [InlineData(260_000L, "fat", true)]
    [InlineData(260_000L, "vfat", true)]
    [InlineData(260_000L, "msdos", true)]
    [InlineData(260_000L, "exFAT", false)]
    [InlineData(260_000L, "exfat", false)]
    [InlineData(260_000L, "NTFS", false)]
    [InlineData(260_000L, null, false)]
    [InlineData(256_000L, "FAT32", false)]
    internal async Task AnalyzeWarnings_CreateOntoAFatDrive_WarnsOnlyWhenThePacksCanOutgrowTheFolderLimit(
        long sizeInMebibytes,
        string? driveFormat,
        bool expectWarning
    )
    {
        var driveRoot = Path.GetPathRoot(DestinationDir)!;
        var sourceFile = Path.Join(SourceDir, "large.bin");

        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(ScanWithSizes((sourceFile, sizeInMebibytes * 1024 * 1024)));
        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns(driveRoot);
        _ = this.systemStorage.IsDriveReady(driveRoot).Returns(false);
        _ = this.systemStorage.GetDriveFormat(driveRoot).Returns(driveFormat);
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        MessageCode[] expectedCodes = expectWarning ? [MessageCode.FatFileSystemWarning] : [];
        Assert.Equal(expectedCodes, Codes(warnings));
    }

    [Fact]
    internal async Task AnalyzeWarnings_SourceSizesBeyondWhatALongHolds_SaturateInsteadOfWrapping()
    {
        var driveRoot = Path.GetPathRoot(DestinationDir)!;
        var huge = Path.Join(SourceDir, "huge.bin");
        var small = Path.Join(SourceDir, "small.bin");

        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.directoryScan
            .ScanDirectoryAsync(SourceDir, Arg.Any<CancellationToken>())
            .Returns(ScanWithSizes((huge, long.MaxValue - 10), (small, 100L)));
        _ = this.systemStorage.GetPathRoot(DestinationDir).Returns(driveRoot);
        _ = this.systemStorage.IsDriveReady(driveRoot).Returns(true);
        _ = this.systemStorage.GetAvailableFreeSpace(driveRoot).Returns(long.MaxValue - 1);
        _ = this.passwordService
            .AnalyzePasswordStrength(Arg.Any<string>())
            .Returns(PasswordStrength.Strong);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(ValidRequest(SourceDir, DestinationDir), TestContext.Current.CancellationToken);

        var lowSpace = Assert.Single(warnings, static w => w.Code is MessageCode.LowDiskSpaceFormat);
        Assert.Equal<object>([new ByteCount(long.MaxValue - 1), new ByteCount(long.MaxValue)], lowSpace.Args);
    }

    [Fact]
    internal async Task AnalyzeWarnings_RestoreIntoAFolderThatDoesNotExistYet_ReportsNothingWithoutListingIt()
    {
        _ = this.fileOperations.DirectoryExists(SourceDir).Returns(true);
        _ = this.fileOperations.DirectoryExists(DestinationDir).Returns(false);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(
                ValidRequest(SourceDir, DestinationDir, operation: ValidatedOperation.Restore),
                TestContext.Current.CancellationToken
            );

        Assert.Empty(warnings);
        _ = await this.fileOperations.DidNotReceive()
            .GetFilesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(PasswordBreachStatus.Breached, true)]
    [InlineData(PasswordBreachStatus.NotBreached, false)]
    [InlineData(PasswordBreachStatus.Unavailable, false)]
    internal async Task AnalyzeErrors_CreateAskingForTheBreachCheck_RefusesOnlyABreachedPassword(
        PasswordBreachStatus status,
        bool refused
    )
    {
        this.ArrangeCreateWithNothingToReport();
        _ = this.passwordService
            .CheckPasswordBreachAsync("Str0ng-Passw0rd!", Arg.Any<CancellationToken>())
            .Returns(status);

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(BreachCheckedCreate(), TestContext.Current.CancellationToken);

        MessageCode[] expected = refused ? [MessageCode.PasswordBreached] : [];
        Assert.Equal(expected, Codes(errors));
    }

    [Theory]
    [InlineData(PasswordBreachStatus.Unavailable, true)]
    [InlineData(PasswordBreachStatus.NotBreached, false)]
    [InlineData(PasswordBreachStatus.Breached, false)]
    internal async Task AnalyzeWarnings_CreateAskingForTheBreachCheck_WarnsOnlyWhenTheCheckCouldNotBeCompleted(
        PasswordBreachStatus status,
        bool warned
    )
    {
        this.ArrangeCreateWithNothingToReport();
        _ = this.passwordService
            .CheckPasswordBreachAsync("Str0ng-Passw0rd!", Arg.Any<CancellationToken>())
            .Returns(status);

        var warnings = await this.CreateSut()
            .AnalyzeWarningsAsync(BreachCheckedCreate(), TestContext.Current.CancellationToken);

        MessageCode[] expected = warned ? [MessageCode.PasswordBreachCheckUnavailable] : [];
        Assert.Equal(expected, Codes(warnings));
    }

    [Fact]
    internal async Task AnalyzeErrorsAndWarnings_CreateNotAskingForTheBreachCheck_NeverConsultTheService()
    {
        this.ArrangeCreateWithNothingToReport();
        var sut = this.CreateSut();
        var request = BreachCheckedCreate(checkPasswordBreach: false);

        var errors = await sut.AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);
        var warnings = await sut.AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Empty(errors),
            () => Assert.Empty(warnings)
        );
        _ = await this.passwordService.DidNotReceive()
            .CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task AnalyzeErrors_CreateWithAnotherError_DoesNotConsultTheBreachService()
    {
        this.ArrangeCreateWithNothingToReport();

        var errors = await this.CreateSut()
            .AnalyzeErrorsAsync(
                BreachCheckedCreate(confirmPassword: "Other-Passw0rd!"),
                TestContext.Current.CancellationToken
            );

        MessageCode[] expected = [MessageCode.PasswordMismatch];
        Assert.Equal(expected, Codes(errors));
        _ = await this.passwordService.DidNotReceive()
            .CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task AnalyzeErrorsThenWarnings_OfOneCreate_ConsultTheBreachServiceOnceAndAgainForANewRequest()
    {
        this.ArrangeCreateWithNothingToReport();
        _ = this.passwordService
            .CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(PasswordBreachStatus.Unavailable);
        var sut = this.CreateSut();
        var request = BreachCheckedCreate();

        var errors = await sut.AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);
        var warnings = await sut.AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);
        var callsForOneRequest = this.passwordService.ReceivedCalls().Count(
            static call => call.GetMethodInfo().Name is nameof(IPasswordService.CheckPasswordBreachAsync)
        );
        var confirmedErrors = await sut.AnalyzeErrorsAsync(
            request with { ProceedOnWarnings = true },
            TestContext.Current.CancellationToken
        );

        MessageCode[] expectedWarnings = [MessageCode.PasswordBreachCheckUnavailable];
        Assert.Multiple(
            () => Assert.Empty(errors),
            () => Assert.Equal(expectedWarnings, Codes(warnings)),
            () => Assert.Equal(1, callsForOneRequest),
            () => Assert.Empty(confirmedErrors)
        );
        _ = await this.passwordService.Received(2)
            .CheckPasswordBreachAsync("Str0ng-Passw0rd!", Arg.Any<CancellationToken>());
    }

    [Theory]
    [MemberData(nameof(BreachServiceFailureCases))]
    internal async Task AnalyzeErrorsAndWarnings_BreachServiceFails_TreatTheCheckAsNotCompleted(Exception failure)
    {
        this.ArrangeCreateWithNothingToReport();
        _ = this.passwordService
            .CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(failure);
        var sut = this.CreateSut();
        var request = BreachCheckedCreate();

        var errors = await sut.AnalyzeErrorsAsync(request, TestContext.Current.CancellationToken);
        var warnings = await sut.AnalyzeWarningsAsync(request, TestContext.Current.CancellationToken);

        MessageCode[] expectedWarnings = [MessageCode.PasswordBreachCheckUnavailable];
        Assert.Multiple(
            () => Assert.Empty(errors),
            () => Assert.Equal(expectedWarnings, Codes(warnings))
        );
    }

    [Fact]
    internal async Task AnalyzeErrors_BreachCheckCancelledByTheCaller_PropagatesTheCancellation()
    {
        this.ArrangeCreateWithNothingToReport();
        using CancellationTokenSource cancellation = new();
        _ = this.passwordService
            .CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await cancellation.CancelAsync();
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return PasswordBreachStatus.NotBreached;
            });

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.CreateSut().AnalyzeErrorsAsync(BreachCheckedCreate(), cancellation.Token)
        );
    }
}
