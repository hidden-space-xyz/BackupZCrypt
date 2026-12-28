using System.Globalization;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.UnitTests.Application.Backup;

/// <summary>
/// Tests for <see cref="BackupRequestValidator"/>.
/// </summary>
public sealed class BackupRequestValidatorTests
{
    private static readonly string Source = TestPaths.Combine("source");

    private static readonly string Destination = TestPaths.Combine("backup");

    private static readonly char Separator = Path.DirectorySeparatorChar;

    private static readonly bool IgnoresCase = PathNormalizationHelper.PathComparer is StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Gets the operations that validate a request against a destination.
    /// </summary>
    public static TheoryData<string> Operations => ["create", "update", "restore"];

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task AValidRequestHasNoErrors(string operation)
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Request(operation));

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task AnUnusableSourcePathIsTheOnlyErrorReported()
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Create(source: "relative", password: string.Empty));

        MessageAssert.Equal([MessageAssert.Message(MessageCode.PathMustBeAbsoluteFormat, "relative")], errors);
    }

    [Fact]
    internal async Task BothUnusablePathsAreReportedSourceFirst()
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Create(source: "src", destination: "dst\0"));

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.PathMustBeAbsoluteFormat, "src"),
                MessageAssert.Message(MessageCode.PathInvalidCharactersFormat, "dst\0"),
            ],
            errors
        );
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task BlankPathsAreReportedAsEmpty(string operation)
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Request(operation, source: "  ", destination: string.Empty));

        MessageAssert.Codes([MessageCode.SourcePathEmpty, MessageCode.DestinationPathEmpty], errors);
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task ASourceThatIsAFileIsRejected(string operation)
    {
        var fixture = new Fixture();
        var file = fixture.FileSystem.AddFile(TestPaths.Combine("file.txt"), [1]);

        var errors = await fixture.ErrorsAsync(Request(operation, source: file));

        MessageAssert.Codes([MessageCode.SourceMustBeDirectory], errors);
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task AMissingSourceIsReportedWithItsNormalizedPath(string operation)
    {
        var fixture = new Fixture();
        var missing = TestPaths.Combine("missing");

        var errors = await fixture.ErrorsAsync(Request(operation, source: " \"" + missing + "\" "));

        MessageAssert.Equal([MessageAssert.Message(MessageCode.SourcePathNotExistFormat, missing)], errors);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    internal async Task ASourceWithNoFileToBackUpIsRejected(string operation)
    {
        var fixture = new Fixture(withSourceFile: false);
        _ = fixture.FileSystem.AddDirectory(Source);

        var errors = await fixture.ErrorsAsync(Request(operation));

        MessageAssert.Codes([MessageCode.SourceDirectoryEmpty], errors);
    }

    [Fact]
    internal async Task ASourceHoldingOnlyLinksIsReportedAsSuch()
    {
        var fixture = new Fixture(withSourceFile: false);
        fixture.FileSystem.MarkReparsePoint(fixture.FileSystem.AddFile(Path.Join(Source, "link.txt"), [1]));

        var errors = await fixture.ErrorsAsync(Create());

        MessageAssert.Codes([MessageCode.SourceOnlyLinks], errors);
    }

    [Fact]
    internal async Task AnEmptySourceAlsoReportsTheFoldersThatCouldNotBeRead()
    {
        var fixture = new Fixture(withSourceFile: false);
        fixture.FileSystem.MarkInaccessible(fixture.FileSystem.AddDirectory(Path.Join(Source, "locked")));

        var errors = await fixture.ErrorsAsync(Update());

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.SourceDirectoryEmpty),
                MessageAssert.Message(
                    MessageCode.InaccessibleFolderFormat,
                    "locked",
                    MessageAssert.Message(MessageCode.ReasonAccessDenied)
                ),
            ],
            errors
        );
    }

    [Fact]
    internal async Task ARestoreAcceptsABackupFolderWithoutLookingForFilesToBackUp()
    {
        var fixture = new Fixture(withSourceFile: false);
        _ = fixture.FileSystem.AddDirectory(Source);

        var errors = await fixture.ErrorsAsync(Restore());

        Assert.Empty(errors);
        Assert.Equal(0, fixture.FileSystem.CountOf(FileOperation.Scan));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("restore")]
    internal async Task ASourceThatCannotBeListedIsReportedAsAccessDenied(string operation)
    {
        var fixture = new Fixture();
        fixture.FileSystem.MarkInaccessible(Source);

        var errors = await fixture.ErrorsAsync(Request(operation));

        MessageAssert.Codes([MessageCode.SourceAccessDenied], errors);
    }

    [Theory]
    [InlineData("update", FileOperation.Scan)]
    [InlineData("restore", FileOperation.List)]
    internal async Task ASourceThatFailsToOpenIsReportedWithTheReason(string operation, FileOperation failing)
    {
        var fixture = new Fixture();
        fixture.FileSystem.Fault = (kind, _) => kind == failing ? new IOException("device error") : null;

        var errors = await fixture.ErrorsAsync(Request(operation));

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.SourceAccessErrorFormat,
                    MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "device error")
                ),
            ],
            errors
        );
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task ADestinationOnADriveThatIsNotReadyIsRejected(string operation)
    {
        var fixture = new Fixture();
        _ = fixture.Storage.IsDriveReady(TestPaths.SystemRoot).Returns(false);

        var errors = await fixture.ErrorsAsync(Request(operation));

        MessageAssert.Equal(
            [MessageAssert.Message(MessageCode.DestinationDriveNotAccessibleFormat, TestPaths.SystemRoot)],
            errors
        );
    }

    [Fact]
    internal async Task ADestinationWhoseDriveCannotBeDeterminedIsNotRejected()
    {
        var fixture = new Fixture();
        _ = fixture.Storage.GetPathRoot(Arg.Any<string>()).Returns((string?)null);
        _ = fixture.Storage.IsDriveReady(Arg.Any<string>()).Returns(false);

        var errors = await fixture.ErrorsAsync(Create());

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task ADestinationThatCannotBeInspectedIsReportedWithTheReason()
    {
        var fixture = new Fixture();
        _ = fixture.Storage.GetPathRoot(Arg.Any<string>()).Throws(new UnauthorizedAccessException());

        var errors = await fixture.ErrorsAsync(Create());

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DestinationInvalidFormat,
                    MessageAssert.Message(MessageCode.ReasonAccessDenied)
                ),
            ],
            errors
        );
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task ADestinationThatIsAFileIsRejected(string operation)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Destination, [1]);

        var errors = await fixture.ErrorsAsync(Request(operation));

        MessageAssert.Codes([MessageCode.DestinationIsFile], errors);
    }

    [Fact]
    internal async Task ACreateNeverWritesIntoAFolderHoldingOtherData()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, BackupConstants.ManifestFileName), [1]);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "family-photo.jpg"), [1]);

        var errors = await fixture.ErrorsAsync(Create());

        MessageAssert.Codes([MessageCode.DestinationNotEmpty], errors);
    }

    [Fact]
    internal async Task ACreateMayReplaceAFolderHoldingOnlyABackup()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, BackupConstants.ManifestFileName), [1]);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "chunks", "0123456789abcdef0123456789abcdef.bzc"), [1]);

        var errors = await fixture.ErrorsAsync(Create());

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("restore")]
    internal async Task OnlyACreateRequiresADestinationFreeOfOtherData(string operation)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "notes.txt"), [1]);

        var errors = await fixture.ErrorsAsync(Request(operation));

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task ACreateIntoADestinationThatCannotBeListedIsRejected()
    {
        var fixture = new Fixture();
        fixture.FileSystem.MarkInaccessible(fixture.FileSystem.AddDirectory(Destination));

        var errors = await fixture.ErrorsAsync(Create());

        MessageAssert.Codes([MessageCode.DestinationAccessDenied], errors);
    }

    [Fact]
    internal async Task ACreateIntoADestinationThatFailsToListIsReportedWithTheReason()
    {
        var fixture = new Fixture();
        var destination = fixture.FileSystem.AddDirectory(Destination);
        fixture.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.List && path == destination ? new IOException("busy") : null;

        var errors = await fixture.ErrorsAsync(Create());

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DestinationInvalidFormat,
                    MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "busy")
                ),
            ],
            errors
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    internal async Task ACreateRequiresBothPasswordFields(string blank)
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Create(password: blank, confirm: blank));

        MessageAssert.Codes([MessageCode.PasswordRequired, MessageCode.ConfirmPasswordRequired], errors);
    }

    [Theory]
    [InlineData("1234567", MessageCode.PasswordTooShort)]
    [InlineData(" 12345678", MessageCode.PasswordLeadingTrailingSpaces)]
    [InlineData("12345678\t", MessageCode.PasswordLeadingTrailingSpaces)]
    internal async Task ACreateRejectsAnUnusablePassword(string password, MessageCode expected)
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Create(password: password));

        MessageAssert.Codes([expected], errors);
    }

    [Theory]
    [InlineData(PasswordConstants.MinLength)]
    [InlineData(PasswordConstants.MaxLength)]
    internal async Task ACreateAcceptsPasswordsAtTheLengthLimits(int length)
    {
        var fixture = new Fixture();
        var password = new string('p', length);

        var errors = await fixture.ErrorsAsync(Create(password: password));

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task ACreateRejectsAPasswordOneCharacterTooLong()
    {
        var fixture = new Fixture();
        var password = new string('p', PasswordConstants.MaxLength + 1);

        var errors = await fixture.ErrorsAsync(Create(password: password));

        MessageAssert.Codes([MessageCode.PasswordTooLong], errors);
    }

    [Fact]
    internal async Task EveryPasswordProblemIsReportedAtOnce()
    {
        var fixture = new Fixture();
        var password = " " + new string('p', PasswordConstants.MaxLength) + " ";

        var errors = await fixture.ErrorsAsync(Create(password: password, confirm: "other"));

        MessageAssert.Codes(
            [MessageCode.PasswordTooLong, MessageCode.PasswordLeadingTrailingSpaces, MessageCode.PasswordMismatch],
            errors
        );
    }

    [Theory]
    [InlineData("update")]
    [InlineData("restore")]
    internal async Task OpeningAnArchiveOnlyRequiresSomePassword(string operation)
    {
        var fixture = new Fixture();

        Assert.Empty(await fixture.ErrorsAsync(Request(operation, password: " ab ")));
        MessageAssert.Codes([MessageCode.PasswordRequired], await fixture.ErrorsAsync(Request(operation, password: " ")));
    }

    [Theory]
    [InlineData("", MessageCode.ConfirmPasswordRequired)]
    [InlineData("  ", MessageCode.ConfirmPasswordRequired)]
    [InlineData(TestPasswords.OtherStrong, MessageCode.PasswordMismatch)]
    [InlineData("QUARTZ-MEADOW-LANTERN-7319-ORBIT!", MessageCode.PasswordMismatch)]
    internal async Task ACreateRequiresTheExactPasswordTwice(string confirmation, MessageCode expected)
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Create(confirm: confirmation));

        MessageAssert.Codes([expected], errors);
    }

    [Theory]
    [InlineData("encryption")]
    [InlineData("keyDerivation")]
    [InlineData("compression")]
    internal async Task ACreateNamingAnAlgorithmTheCatalogDoesNotOfferIsRejected(string missing)
    {
        var fixture = new Fixture();
        _ = fixture.Catalog.EncryptionAlgorithms.Returns(
            missing is "encryption" ? [EncryptionAlgorithm.Aegis256] : [EncryptionAlgorithm.XChaCha20Poly1305]
        );
        _ = fixture.Catalog.KeyDerivationAlgorithms.Returns(
            missing is "keyDerivation" ? [KeyDerivationAlgorithm.Argon2id] : [KeyDerivationAlgorithm.Scrypt]
        );
        _ = fixture.Catalog.CompressionModes.Returns(
            missing is "compression" ? [CompressionMode.None] : [CompressionMode.Full]
        );

        var errors = await fixture.ErrorsAsync(
            Create() with
            {
                EncryptionAlgorithm = EncryptionAlgorithm.XChaCha20Poly1305,
                KeyDerivationAlgorithm = KeyDerivationAlgorithm.Scrypt,
                Compression = CompressionMode.Full,
            }
        );

        MessageAssert.Codes([MessageCode.AlgorithmNotSupported], errors);
    }

    [Fact]
    internal async Task ACreateNamingAnUndefinedAlgorithmIsRejected()
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Create() with { EncryptionAlgorithm = (EncryptionAlgorithm)42 });

        MessageAssert.Codes([MessageCode.AlgorithmNotSupported], errors);
    }

    [Theory]
    [InlineData("create", new[] { MessageCode.DestinationNotEmpty, MessageCode.SourceDestinationSameDirectory })]
    [InlineData("update", new[] { MessageCode.SourceDestinationSameDirectory })]
    [InlineData("restore", new[] { MessageCode.SourceDestinationSameDirectory })]
    internal async Task TheSameFolderCannotBeBothSourceAndDestination(string operation, MessageCode[] expected)
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Request(operation, destination: Source));

        MessageAssert.Codes(expected, errors);
    }

    [Theory]
    [InlineData("{0}{1}.")]
    [InlineData("{0}{1}sub{1}..")]
    [InlineData("{0}{1}{1}sub{1}{1}..")]
    [InlineData("\"{0}\"")]
    internal async Task SpellingsOfTheSourceFolderAreRecognizedAsTheSameFolder(string format)
    {
        var fixture = new Fixture();
        var destination = string.Format(CultureInfo.InvariantCulture, format, Source, Separator);

        var errors = await fixture.ErrorsAsync(Update(destination: destination));

        MessageAssert.Codes([MessageCode.SourceDestinationSameDirectory], errors);
    }

    [Fact]
    internal async Task ForwardSlashesSpellTheSameFolderOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows accepts both separators.");
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Update(destination: Source.Replace('\\', '/')));

        MessageAssert.Codes([MessageCode.SourceDestinationSameDirectory], errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task ATrailingSeparatorStillSpellsTheSameFolder(bool onDestination)
    {
        var fixture = new Fixture();
        var withSeparator = Source + Separator;

        var errors = await fixture.ErrorsAsync(
            onDestination
                ? Update(destination: withSeparator)
                : Update(source: withSeparator, destination: Source)
        );

        MessageAssert.Codes([MessageCode.SourceDestinationSameDirectory], errors);
    }

    [Fact]
    internal async Task AVariantInLetterCaseIsTheSameFolderExactlyWhenPathsIgnoreCase()
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Update(destination: Source.ToUpperInvariant()));

        MessageAssert.Codes(IgnoresCase ? [MessageCode.SourceDestinationSameDirectory] : [], errors);
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task ADestinationInsideTheSourceIsRejected(string operation)
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Request(operation, destination: Path.Join(Source, "nested", "backup")));

        MessageAssert.Codes([MessageCode.DestinationInsideSource], errors);
    }

    [Theory]
    [InlineData("create", new[] { MessageCode.DestinationNotEmpty, MessageCode.SourceInsideDestination })]
    [InlineData("update", new[] { MessageCode.SourceInsideDestination })]
    [InlineData("restore", new MessageCode[0])]
    internal async Task ASourceInsideTheDestinationIsRejectedExceptForARestore(string operation, MessageCode[] expected)
    {
        var fixture = new Fixture(withSourceFile: false);
        var source = Path.Join(Destination, "inner");
        _ = fixture.FileSystem.AddFile(Path.Join(source, "a.txt"), [1]);

        var errors = await fixture.ErrorsAsync(Request(operation, source: source));

        MessageAssert.Codes(expected, errors);
    }

    [Fact]
    internal async Task ASiblingWhoseNameMerelyStartsWithTheSourceNameIsNotInsideIt()
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Create(destination: Source + "-backup"));

        Assert.Empty(errors);
    }

    [Fact]
    internal async Task ADestinationAnywhereOnADriveIsInsideASourceAtItsRoot()
    {
        var fixture = new Fixture();

        var errors = await fixture.ErrorsAsync(Restore(source: TestPaths.SystemRoot));

        MessageAssert.Codes([MessageCode.DestinationInsideSource], errors);
    }

    [Fact]
    internal async Task AMissingSourceIsNotReportedAsOverlapping()
    {
        var fixture = new Fixture(withSourceFile: false);
        var missing = TestPaths.Combine("missing");

        var errors = await fixture.ErrorsAsync(Create(source: missing, destination: Path.Join(missing, "backup")));

        MessageAssert.Codes([MessageCode.SourcePathNotExistFormat], errors);
    }

    [Fact]
    internal async Task ASourceThatCannotBeProbedForOverlapIsNotReportedAsOverlapping()
    {
        var fixture = new Fixture();
        var source = InMemoryFileSystem.Normalize(Source);
        var probes = 0;
        fixture.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.Probe && path == source && ++probes is 3 ? new IOException("device gone") : null;

        var errors = await fixture.ErrorsAsync(Update(destination: Path.Join(Source, "backup")));

        Assert.Empty(errors);
        Assert.Equal(3, probes);
    }

    [Fact]
    internal async Task CancellingTheSourceWalkCancelsTheValidation()
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => fixture.AnalyzeAsync(Create(), cancellation.Token)
        );
    }

    [Fact]
    internal async Task ABreachedPasswordIsRefusedWhenTheCreateAsksForTheCheck()
    {
        var fixture = new Fixture { BreachStatus = PasswordBreachStatus.Breached };

        var errors = await fixture.ErrorsAsync(Create(checkBreach: true));

        MessageAssert.Codes([MessageCode.PasswordBreached], errors);
        _ = fixture.Passwords.Received(1).CheckPasswordBreachAsync(TestPasswords.Strong, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(PasswordBreachStatus.NotBreached)]
    [InlineData(PasswordBreachStatus.Unavailable)]
    internal async Task APasswordNotKnownToBeBreachedIsNoError(PasswordBreachStatus status)
    {
        var fixture = new Fixture { BreachStatus = status };

        Assert.Empty(await fixture.ErrorsAsync(Create(checkBreach: true)));
    }

    [Fact]
    internal async Task TheBreachServiceIsNotConsultedWhenTheCreateDoesNotAskForIt()
    {
        var fixture = new Fixture { BreachStatus = PasswordBreachStatus.Breached };
        var request = Create(checkBreach: false);

        Assert.Empty(await fixture.ErrorsAsync(request));
        Assert.Empty(await fixture.WarningsAsync(request));
        _ = fixture.Passwords.DidNotReceive().CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task TheBreachServiceIsNotConsultedForARequestWithOtherErrors()
    {
        var fixture = new Fixture { BreachStatus = PasswordBreachStatus.Breached };

        var errors = await fixture.ErrorsAsync(Create(checkBreach: true, confirm: "mismatch"));

        MessageAssert.Codes([MessageCode.PasswordMismatch], errors);
        _ = fixture.Passwords.DidNotReceive().CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task TheBreachCheckRunsOncePerAnalysisAcrossErrorsAndWarnings()
    {
        var fixture = new Fixture { BreachStatus = PasswordBreachStatus.Unavailable };

        MessageAssert.Codes(
            [MessageCode.PasswordBreachCheckUnavailable],
            await fixture.WarningsAsync(Create(checkBreach: true))
        );

        _ = fixture.Passwords.Received(1).CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task ALaterAnalysisChecksThePasswordAgain(bool sameRequest)
    {
        var fixture = new Fixture { BreachStatus = PasswordBreachStatus.NotBreached };
        var request = Create(checkBreach: true);

        Assert.Empty(await fixture.ErrorsAsync(request));
        fixture.BreachStatus = PasswordBreachStatus.Breached;
        var errors = await fixture.ErrorsAsync(sameRequest ? request : Create(checkBreach: true));

        MessageAssert.Codes([MessageCode.PasswordBreached], errors);
    }

    [Fact]
    internal async Task ABreachedPasswordIsRefusedEvenWhenTheCreateProceedsPastWarnings()
    {
        var fixture = new Fixture { BreachStatus = PasswordBreachStatus.Breached };

        var errors = await fixture.ErrorsAsync(Create(checkBreach: true) with { ProceedOnWarnings = true });

        MessageAssert.Codes([MessageCode.PasswordBreached], errors);
    }

    [Fact]
    internal async Task ABreachCheckThatFailsReadsAsUnavailableAndNeverAsSafe()
    {
        var fixture = new Fixture();
        _ = fixture.Passwords.CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("offline"));
        var request = Create(checkBreach: true);

        Assert.Empty(await fixture.ErrorsAsync(request));
        MessageAssert.Codes([MessageCode.PasswordBreachCheckUnavailable], await fixture.WarningsAsync(request));
    }

    [Fact]
    internal async Task ABreachCheckThatTimesOutOnItsOwnReadsAsUnavailable()
    {
        var fixture = new Fixture();
        _ = fixture.Passwords.CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("timeout"));
        var request = Create(checkBreach: true);

        Assert.Empty(await fixture.ErrorsAsync(request));
        MessageAssert.Codes([MessageCode.PasswordBreachCheckUnavailable], await fixture.WarningsAsync(request));
    }

    [Fact]
    internal async Task CancellingTheBreachCheckCancelsTheValidation()
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        _ = fixture.Passwords.CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await cancellation.CancelAsync();
                call.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return PasswordBreachStatus.NotBreached;
            });

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => fixture.AnalyzeAsync(Create(checkBreach: true), cancellation.Token)
        );
    }

    [Theory]
    [InlineData("relative", null, null, MessageCode.PathMustBeAbsoluteFormat)]
    [InlineData(null, " ", null, MessageCode.DestinationPathEmpty)]
    [InlineData(null, null, "mismatch", MessageCode.PasswordMismatch)]
    internal async Task NoWarningIsLookedForInARequestWithErrors(string? source, string? destination, string? confirm, MessageCode expected)
    {
        var fixture = new Fixture { Strength = PasswordStrength.VeryWeak };

        var (errors, warnings) = await fixture.AnalyzeAsync(Create(source, destination, confirm: confirm));

        MessageAssert.Codes([expected], errors);
        Assert.Empty(warnings);
        _ = fixture.Passwords.DidNotReceive().AnalyzePasswordStrength(Arg.Any<string>());
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task NoWarningIsLookedForInARequestThatProceedsPastThem(string operation)
    {
        var fixture = new Fixture { Strength = PasswordStrength.VeryWeak };
        fixture.FileSystem.MarkReparsePoint(fixture.FileSystem.AddFile(Path.Join(Source, "link"), [1]));
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, BackupConstants.ManifestFileName), [1]);

        Assert.NotEmpty(await fixture.WarningsAsync(Request(operation)));
        fixture.Passwords.ClearReceivedCalls();

        var (errors, warnings) = await fixture.AnalyzeAsync(Request(operation) with { ProceedOnWarnings = true });

        Assert.Empty(errors);
        Assert.Empty(warnings);
        _ = fixture.Passwords.DidNotReceive().AnalyzePasswordStrength(Arg.Any<string>());
    }

    [Fact]
    internal async Task ACreateThatReplacesABackupWarnsAboutIt()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, BackupConstants.ManifestFileName), [1]);

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Codes([MessageCode.DestinationContainsBackup], warnings);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef.bzc")]
    [InlineData("0123456789abcdef0123456789abcdef.bzc" + BackupConstants.QuarantineExtension)]
    internal async Task ACreateThatDeletesPacksLeftWithoutAManifestWarnsAboutIt(string pack)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "chunks", pack), [1]);

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Codes([MessageCode.DestinationContainsBackup], warnings);
    }

    [Fact]
    internal async Task AFolderWithLeftoversButNoPackHoldsNoBackupToReplace()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, BackupConstants.LockFileName), []);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "chunks", ".0123456789abcdef01234567.tmp"), [1]);

        Assert.Empty(await fixture.WarningsAsync(Create()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task ADestinationThatCannotBeListedIsWarnedAboutWithTheReasonAndTheOthersStillRun(bool accessDenied)
    {
        var fixture = new Fixture { Strength = PasswordStrength.Fair };
        var destination = fixture.FileSystem.AddDirectory(Destination);
        var listings = 0;
        fixture.FileSystem.Fault = (operation, path) => operation is FileOperation.List && path == destination && ++listings is 2
            ? accessDenied ? new UnauthorizedAccessException("denied") : new IOException("busy")
            : null;

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DestinationInvalidFormat,
                    accessDenied
                        ? MessageAssert.Message(MessageCode.ReasonAccessDenied)
                        : MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "busy")
                ),
                MessageAssert.Message(MessageCode.WeakPasswordWarning),
            ],
            warnings
        );
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    internal async Task EntriesTheBackupWillLeaveOutAreReported(string operation)
    {
        var fixture = new Fixture();
        fixture.FileSystem.MarkReparsePoint(fixture.FileSystem.AddFile(Path.Join(Source, "link-b"), [1]));
        fixture.FileSystem.MarkReparsePoint(fixture.FileSystem.AddDirectory(Path.Join(Source, "link-a")));
        fixture.FileSystem.MarkInaccessible(fixture.FileSystem.AddDirectory(Path.Join(Source, "locked")));
        _ = fixture.FileSystem.AddFile(Path.Join(Source, "cafe\u0301.txt"), [1]);
        _ = fixture.FileSystem.AddFile(Path.Join(Source, "café.txt"), [2]);

        var warnings = await fixture.WarningsAsync(Request(operation));

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.SourceLinksSkippedFormat, 2, PathSample.Of(["link-a", "link-b"])),
                MessageAssert.Message(MessageCode.SourceInaccessibleFoldersFormat, 1, PathSample.Of(["locked"])),
                MessageAssert.Message(MessageCode.SourceNameCollisionsFormat, 1, PathSample.Of(["café.txt"])),
            ],
            warnings
        );
    }

    [Fact]
    internal async Task NamesAManifestCannotRecordAreReported()
    {
        var outside = Path.Join(TestPaths.Root, "outside.txt");
        var fixture = new Fixture(
            scan: Scan(
                new ScannedFile(Path.Join(Source, "a.txt"), 3, InMemoryFileSystem.DefaultWriteTime),
                new ScannedFile(outside, 10, InMemoryFileSystem.DefaultWriteTime)
            )
        );

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.SourceUnsupportedNamesFormat,
                    1,
                    PathSample.Of([Path.Join("..", "outside.txt")])
                ),
            ],
            warnings
        );
    }

    [Fact]
    internal async Task EmptyFoldersAManifestCannotRecordAreReportedWithTheFiles()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Path.Join(Source, "folder\ud800"));
        _ = fixture.FileSystem.AddFile(Path.Join(Source, "zfile\ud800.txt"), [1]);

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.SourceUnsupportedNamesFormat,
                    2,
                    PathSample.Of(["zfile\ud800.txt", "folder\ud800"])
                ),
            ],
            warnings
        );
    }

    [Theory]
    [InlineData(1199, true)]
    [InlineData(1200, false)]
    [InlineData(-1, false)]
    internal async Task ACreateWarnsWhenTheDriveHasLessThanTheEstimatedSpace(long available, bool warns)
    {
        var fixture = new Fixture(withSourceFile: false);
        _ = fixture.FileSystem.AddFile(Path.Join(Source, "a.bin"), new byte[600]);
        _ = fixture.FileSystem.AddFile(Path.Join(Source, "b.bin"), new byte[400]);
        _ = fixture.Storage.GetAvailableFreeSpace(Destination).Returns(available);

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Equal(
            warns
                ? [MessageAssert.Message(MessageCode.LowDiskSpaceFormat, new ByteCount(available), new ByteCount(1200))]
                : [],
            warnings
        );
    }

    [Fact]
    internal async Task FreeSpaceIsNotQueriedOnADriveThatIsNotReady()
    {
        var fixture = new Fixture();
        _ = fixture.Storage.IsDriveReady(Arg.Any<string>()).Returns(true, false);
        _ = fixture.Storage.GetAvailableFreeSpace(Arg.Any<string>()).Returns(0);

        Assert.Empty(await fixture.WarningsAsync(Create()));
        _ = fixture.Storage.DidNotReceive().GetAvailableFreeSpace(Arg.Any<string>());
    }

    [Theory]
    [InlineData("FAT32", true)]
    [InlineData("fat", true)]
    [InlineData("FAT16", true)]
    [InlineData("vfat", true)]
    [InlineData("MSDOS", true)]
    [InlineData("exFAT", false)]
    [InlineData("NTFS", false)]
    [InlineData(null, false)]
    internal async Task ACreateTooLargeForAFatFolderWarnsOnFatDrivesOnly(string? format, bool warns)
    {
        const long size = (16_000L * BackupConstants.MaximumPackSize) + 1;
        var fixture = new Fixture(scan: Scan(new ScannedFile(Path.Join(Source, "huge.bin"), size, InMemoryFileSystem.DefaultWriteTime)));
        _ = fixture.Storage.GetDriveFormat(TestPaths.SystemRoot).Returns(format);

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Codes(warns ? [MessageCode.FatFileSystemWarning] : [], warnings);
    }

    [Fact]
    internal async Task ACreateThatFitsTheFatFolderLimitRaisesNoFatWarning()
    {
        const long size = 16_000L * BackupConstants.MaximumPackSize;
        var fixture = new Fixture(scan: Scan(new ScannedFile(Path.Join(Source, "big.bin"), size, InMemoryFileSystem.DefaultWriteTime)));
        _ = fixture.Storage.GetDriveFormat(Arg.Any<string>()).Returns("FAT32");

        Assert.Empty(await fixture.WarningsAsync(Create()));
        _ = fixture.Storage.DidNotReceive().GetDriveFormat(Arg.Any<string>());
    }

    [Theory]
    [InlineData(PasswordStrength.VeryWeak, true)]
    [InlineData(PasswordStrength.Fair, true)]
    [InlineData(PasswordStrength.Good, false)]
    [InlineData(PasswordStrength.Strong, false)]
    internal async Task ACreateWarnsAboutAPasswordWeakerThanGood(PasswordStrength strength, bool warns)
    {
        var fixture = new Fixture { Strength = strength };

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Codes(warns ? [MessageCode.WeakPasswordWarning] : [], warnings);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("restore")]
    internal async Task AWeakPasswordOfAnExistingArchiveRaisesNoWarning(string operation)
    {
        var fixture = new Fixture { Strength = PasswordStrength.VeryWeak };

        Assert.Empty(await fixture.WarningsAsync(Request(operation)));
        _ = fixture.Passwords.DidNotReceive().AnalyzePasswordStrength(Arg.Any<string>());
    }

    [Fact]
    internal async Task ARestoreIntoAFolderWithFilesWarnsWithTheirCount()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "a.txt"), [1]);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "sub", "b.txt"), [1]);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "sub", "deeper", "c.txt"), [1]);

        var warnings = await fixture.WarningsAsync(Restore());

        MessageAssert.Equal([MessageAssert.Message(MessageCode.DestinationExistingFilesFormat, 3)], warnings);
    }

    [Fact]
    internal async Task ARestoreIntoAnExistingFolderOtherUsersCanOpenWarnsBeforeAnythingElse()
    {
        var fixture = new Fixture();
        fixture.FileSystem.MarkOpenToOtherUsers(fixture.FileSystem.AddDirectory(Destination));

        MessageAssert.Equal(
            [MessageAssert.Message(MessageCode.DestinationOpenToOtherUsers)],
            await fixture.WarningsAsync(Restore())
        );

        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "a.txt"), [1]);

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.DestinationOpenToOtherUsers),
                MessageAssert.Message(MessageCode.DestinationExistingFilesFormat, 1),
            ],
            await fixture.WarningsAsync(Restore())
        );
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    internal async Task ADestinationOtherUsersCanOpenRaisesNoWarningForAnEncryptedBackup(string operation)
    {
        var fixture = new Fixture();
        fixture.FileSystem.MarkOpenToOtherUsers(fixture.FileSystem.AddDirectory(Destination));

        Assert.Empty(await fixture.WarningsAsync(Request(operation)));
    }

    [Fact]
    internal async Task ARestoreIntoAMissingOrEmptyFolderRaisesNoWarning()
    {
        var fixture = new Fixture();

        Assert.Empty(await fixture.WarningsAsync(Restore()));

        _ = fixture.FileSystem.AddDirectory(Path.Join(Destination, "empty-sub"));

        Assert.Empty(await fixture.WarningsAsync(Restore()));
    }

    [Fact]
    internal async Task ARestoreWhoseDestinationCannotBeListedCountsTheFilesTheWalkFindsAndSaysItWasNotFullyRead()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "a.txt"), [1]);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "sub", "b.txt"), [1]);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "deep", "hidden.txt"), [1]);
        fixture.FileSystem.MarkInaccessible(Path.Join(Destination, "deep"));
        fixture.FileSystem.Fault = static (operation, _) =>
            operation is FileOperation.ListFiles ? new PathTooLongException() : null;

        var warnings = await fixture.WarningsAsync(Restore());

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.DestinationExistingFilesFormat, 2),
                MessageAssert.Message(MessageCode.DestinationNotFullyRead),
            ],
            warnings
        );
    }

    [Fact]
    internal async Task ARestoreWarnsWhenAFolderOfItsDestinationCannotBeListedEvenIfNoFileIsFound()
    {
        var fixture = new Fixture();
        fixture.FileSystem.MarkInaccessible(fixture.FileSystem.AddDirectory(Path.Join(Destination, "sub", "denied")));

        var warnings = await fixture.WarningsAsync(Restore());

        MessageAssert.Equal([MessageAssert.Message(MessageCode.DestinationNotFullyRead)], warnings);
    }

    [Fact]
    internal async Task ARestoreWhoseDestinationCanBeListedButNotWalkedKeepsTheCountAndSaysItWasNotFullyRead()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "a.txt"), [1]);
        fixture.FileSystem.Fault = static (operation, _) =>
            operation is FileOperation.Scan ? new IOException("bad sector") : null;

        var warnings = await fixture.WarningsAsync(Restore());

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.DestinationExistingFilesFormat, 1),
                MessageAssert.Message(MessageCode.DestinationNotFullyRead),
            ],
            warnings
        );
    }

    [Fact]
    internal async Task ARestoreWhoseDestinationCanBeNeitherListedNorWalkedSaysItWasNotFullyRead()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "a.txt"), [1]);
        fixture.FileSystem.Fault = static (operation, path) =>
            operation is FileOperation.ListFiles or FileOperation.Scan ? new UnauthorizedAccessException(path) : null;

        var warnings = await fixture.WarningsAsync(Restore());

        MessageAssert.Equal([MessageAssert.Message(MessageCode.DestinationNotFullyRead)], warnings);
    }

    [Fact]
    internal async Task ARestoreCountsWhatTheListingFindsWhenTheWalkFindsMoreInAListableDestination()
    {
        var walk = Scan(
            new ScannedFile(Path.Join(Destination, "a.txt"), 1, InMemoryFileSystem.DefaultWriteTime),
            new ScannedFile(Path.Join(Destination, "placeholder.txt"), 1, InMemoryFileSystem.DefaultWriteTime),
            new ScannedFile(Path.Join(Destination, "cloud", "b.txt"), 1, InMemoryFileSystem.DefaultWriteTime)
        );
        var fixture = new Fixture(scan: walk);
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, "a.txt"), [1]);

        var warnings = await fixture.WarningsAsync(Restore());

        MessageAssert.Equal([MessageAssert.Message(MessageCode.DestinationExistingFilesFormat, 1)], warnings);
    }

    [Fact]
    internal async Task ARestoreRaisesNoWarningWhenOnlyTheWalkFindsFilesInAListableDestination()
    {
        var walk = Scan(new ScannedFile(Path.Join(Destination, "placeholder.txt"), 1, InMemoryFileSystem.DefaultWriteTime));
        var fixture = new Fixture(scan: walk);
        _ = fixture.FileSystem.AddDirectory(Destination);

        Assert.Empty(await fixture.WarningsAsync(Restore()));
    }

    [Fact]
    internal async Task ARestoreRaisesNoWarningAboutUnlistedFoldersItRefusesToWriteInto()
    {
        var cloud = Path.Join(Destination, "cloud");
        var walk = ScanWithUnlisted(
            new InaccessibleDirectory(cloud, new IOException("offline")),
            new InaccessibleDirectory(Path.Join(cloud, "sub", "deeper"), new IOException("offline")),
            new InaccessibleDirectory(Path.Join(Destination, "trailing."), new UnreachableNameException())
        );
        var fixture = new Fixture(scan: walk);
        fixture.FileSystem.MarkReparsePoint(fixture.FileSystem.AddDirectory(cloud));

        Assert.Empty(await fixture.WarningsAsync(Restore()));
    }

    [Fact]
    internal async Task ARestoreWarnsAboutAnUnlistedFolderThatCannotBeInspected()
    {
        var unlisted = Path.Join(Destination, "deep");
        var fixture = new Fixture(scan: ScanWithUnlisted(new InaccessibleDirectory(unlisted, new PathTooLongException())));
        _ = fixture.FileSystem.AddDirectory(Destination);
        fixture.FileSystem.Fault = (operation, path) =>
            operation is FileOperation.Probe && string.Equals(path, unlisted, StringComparison.Ordinal)
                ? new PathTooLongException()
                : null;

        var warnings = await fixture.WarningsAsync(Restore());

        MessageAssert.Equal([MessageAssert.Message(MessageCode.DestinationNotFullyRead)], warnings);
    }

    [Theory]
    [InlineData(nameof(FileOperation.ListFiles))]
    [InlineData(nameof(FileOperation.Scan))]
    internal async Task CancellingTheReadingOfARestoreDestinationCancelsTheAnalysis(string cancelled)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);
        fixture.FileSystem.Fault = (operation, _) =>
            operation == Enum.Parse<FileOperation>(cancelled) ? new OperationCanceledException() : null;

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.AnalyzeAsync(Restore()));
    }

    [Fact]
    internal async Task ASourceThatCannotBeWalkedIsAnErrorAndRaisesNoWarnings()
    {
        var fixture = new Fixture { Strength = PasswordStrength.Weak };
        fixture.FileSystem.MarkReparsePoint(fixture.FileSystem.AddFile(Path.Join(Source, "link"), [1]));
        fixture.FileSystem.Fault = (operation, _) => operation is FileOperation.Scan ? new IOException("bad sector") : null;
        _ = fixture.Storage.GetAvailableFreeSpace(Arg.Any<string>()).Returns(0);

        var (errors, warnings) = await fixture.AnalyzeAsync(Create());

        MessageAssert.Codes([MessageCode.SourceAccessErrorFormat], errors);
        Assert.Empty(warnings);
        Assert.Equal(1, fixture.FileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task ASourceThatVanishesBeforeTheWalkIsReportedWithTheReason()
    {
        var fixture = new Fixture();
        fixture.FileSystem.Fault = (operation, path) => operation is FileOperation.Scan ? new DirectoryNotFoundException(path) : null;

        var errors = await fixture.ErrorsAsync(Create());

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.SourceAccessErrorFormat,
                    MessageAssert.Message(MessageCode.ReasonFileNotFound)
                ),
            ],
            errors
        );
    }

    [Fact]
    internal async Task AProbeFailingPartWayReturnsTheWarningsGatheredSoFar()
    {
        var fixture = new Fixture { Strength = PasswordStrength.VeryWeak };
        _ = fixture.FileSystem.AddFile(Path.Join(Destination, BackupConstants.ManifestFileName), [1]);
        _ = fixture.Storage.GetAvailableFreeSpace(Arg.Any<string>()).Throws(new IOException("gone"));

        var warnings = await fixture.WarningsAsync(Create());

        MessageAssert.Codes([MessageCode.DestinationContainsBackup], warnings);
    }

    [Fact]
    internal async Task CancellingTheWarningAnalysisCancelsIt()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        Assert.Empty((await fixture.AnalyzeAsync(Restore() with { ProceedOnWarnings = true }, cancellation.Token)).Errors);
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.AnalyzeAsync(Restore(), cancellation.Token)
        );
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    internal async Task TheSourceIsWalkedOnceAcrossErrorsAndWarningsAndTheWalkIsKeptInTheScope(string operation)
    {
        var fixture = new Fixture();
        using var scope = new OperationScope();

        var (errors, _) = await fixture.Validator.AnalyzeAsync(Request(operation), scope, TestContext.Current.CancellationToken);
        var snapshot = await scope.ScanSourceAsync(fixture.FileSystem, Source, TestContext.Current.CancellationToken);

        Assert.Empty(errors);
        Assert.NotNull(snapshot);
        Assert.Equal(["a.txt"], snapshot.Files.Select(static file => file.RelativePath));
        Assert.Equal(1, fixture.FileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task ALaterAnalysisOfTheSameRequestWalksTheSourceAgain()
    {
        var fixture = new Fixture();
        var request = Create();
        Assert.Empty(await fixture.WarningsAsync(request));
        fixture.FileSystem.MarkReparsePoint(fixture.FileSystem.AddFile(Path.Join(Source, "link"), [1]));

        var warnings = await fixture.WarningsAsync(request);

        MessageAssert.Codes([MessageCode.SourceLinksSkippedFormat], warnings);
        Assert.Equal(2, fixture.FileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task NoWalkIsKeptForARequestThatDoesNotNeedOne()
    {
        var fixture = new Fixture();
        using var scope = new OperationScope();

        _ = await fixture.Validator.AnalyzeAsync(Restore(), scope, TestContext.Current.CancellationToken);

        Assert.Equal(0, fixture.FileSystem.CountOf(FileOperation.Scan));
        _ = await scope.ScanSourceAsync(fixture.FileSystem, Source, TestContext.Current.CancellationToken);
        Assert.Equal(1, fixture.FileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task MissingArgumentsAreRejected()
    {
        var fixture = new Fixture();
        using var scope = new OperationScope();

        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            () => fixture.Validator.AnalyzeAsync(null!, scope, TestContext.Current.CancellationToken)
        );
        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            () => fixture.Validator.AnalyzeAsync(Create(), null!, TestContext.Current.CancellationToken)
        );
    }

    private static BackupRequest Request(
        string operation,
        string? source = null,
        string? destination = null,
        string password = TestPasswords.Strong
    )
    {
        return operation switch
        {
            "create" => Create(source, destination, password, password),
            "update" => Update(source, destination, password),
            "restore" => Restore(source, destination, password),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };
    }

    private static CreateBackupRequest Create(
        string? source = null,
        string? destination = null,
        string password = TestPasswords.Strong,
        string? confirm = null,
        bool checkBreach = false
    )
    {
        return new CreateBackupRequest(
            source ?? Source,
            destination ?? Destination,
            password,
            confirm ?? password,
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.Automatic,
            CheckPasswordBreach: checkBreach
        );
    }

    private static UpdateBackupRequest Update(string? source = null, string? destination = null, string password = TestPasswords.Strong)
    {
        return new UpdateBackupRequest(source ?? Source, destination ?? Destination, password);
    }

    private static RestoreBackupRequest Restore(string? source = null, string? destination = null, string password = TestPasswords.Strong)
    {
        return new RestoreBackupRequest(source ?? Source, destination ?? Destination, password);
    }

    private static IDirectoryScanService Scan(params ScannedFile[] files)
    {
        var scan = Substitute.For<IDirectoryScanService>();
        _ = scan.ScanDirectoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new DirectoryScan(files, [], [], []));
        return scan;
    }

    private static IDirectoryScanService ScanWithUnlisted(params InaccessibleDirectory[] directories)
    {
        var scan = Substitute.For<IDirectoryScanService>();
        _ = scan.ScanDirectoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new DirectoryScan([], [], directories, []));
        return scan;
    }

    /// <summary>
    /// The validator under test over an in-memory file system and substituted collaborators, set up so that a
    /// request has no errors or warnings unless a test says otherwise.
    /// </summary>
    private sealed class Fixture
    {
        public Fixture(bool withSourceFile = true, IDirectoryScanService? scan = null)
        {
            if (withSourceFile)
            {
                _ = this.FileSystem.AddFile(Path.Join(Source, "a.txt"), [1, 2, 3]);
            }
            else
            {
                _ = this.FileSystem.AddDirectory(TestPaths.Root);
            }

            _ = this.Storage.GetPathRoot(Arg.Any<string>()).Returns(TestPaths.SystemRoot);
            _ = this.Storage.IsDriveReady(Arg.Any<string>()).Returns(true);
            _ = this.Storage.GetAvailableFreeSpace(Arg.Any<string>()).Returns(long.MaxValue);
            _ = this.Storage.GetDriveFormat(Arg.Any<string>()).Returns("NTFS");

            _ = this.Passwords.AnalyzePasswordStrength(Arg.Any<string>()).Returns(_ => this.Strength);
            _ = this.Passwords.CheckPasswordBreachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(_ => this.BreachStatus);

            _ = this.Catalog.EncryptionAlgorithms.Returns(Enum.GetValues<EncryptionAlgorithm>());
            _ = this.Catalog.KeyDerivationAlgorithms.Returns(Enum.GetValues<KeyDerivationAlgorithm>());
            _ = this.Catalog.CompressionModes.Returns(Enum.GetValues<CompressionMode>());

            this.Validator = new BackupRequestValidator(
                this.FileSystem,
                scan ?? this.FileSystem,
                this.Storage,
                this.Passwords,
                this.Catalog
            );
        }

        public InMemoryFileSystem FileSystem { get; } = new();

        public ISystemStorageService Storage { get; } = Substitute.For<ISystemStorageService>();

        public IPasswordService Passwords { get; } = Substitute.For<IPasswordService>();

        public IAlgorithmCatalog Catalog { get; } = Substitute.For<IAlgorithmCatalog>();

        public PasswordStrength Strength { get; set; } = PasswordStrength.Strong;

        public PasswordBreachStatus BreachStatus { get; set; } = PasswordBreachStatus.NotBreached;

        public BackupRequestValidator Validator { get; }

        public async Task<(IReadOnlyList<LocalizableMessage> Errors, IReadOnlyList<LocalizableMessage> Warnings)> AnalyzeAsync(
            BackupRequest request,
            CancellationToken? cancellationToken = null
        )
        {
            using var scope = new OperationScope();
            return await this.Validator.AnalyzeAsync(request, scope, cancellationToken ?? TestContext.Current.CancellationToken);
        }

        public async Task<IReadOnlyList<LocalizableMessage>> ErrorsAsync(BackupRequest request)
        {
            return (await this.AnalyzeAsync(request)).Errors;
        }

        public async Task<IReadOnlyList<LocalizableMessage>> WarningsAsync(BackupRequest request)
        {
            var (errors, warnings) = await this.AnalyzeAsync(request);
            Assert.Empty(errors);
            return warnings;
        }
    }
}
