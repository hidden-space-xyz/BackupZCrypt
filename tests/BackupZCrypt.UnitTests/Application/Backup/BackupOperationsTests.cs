using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.TestUtilities.Threading;
using BackupZCrypt.UnitTests.Application.Support;
using BackupZCrypt.UnitTests.Desktop.Support;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.UnitTests.Application.Backup;

/// <summary>
/// Tests for <see cref="BackupOperations"/>.
/// </summary>
public sealed class BackupOperationsTests
{
    private static readonly string Source = TestPaths.Combine("source");

    private static readonly string Destination = TestPaths.Combine("backup");

    [Fact]
    internal async Task ACreateRunsTheEngineWithTheRequestedAlgorithmsAndTheirDefaultCost()
    {
        var fixture = new Fixture();
        var progress = new RecordingProgress<BackupStatus>();
        var request = Create() with
        {
            EncryptionAlgorithm = EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm = KeyDerivationAlgorithm.Scrypt,
            Compression = CompressionMode.Full,
        };

        var result = await fixture.Operations.CreateAsync(request, progress, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Same(fixture.EngineResult, result.Value.Completion);
        _ = fixture.Scoped.Received(1).CreateAsync(
            Source,
            Destination,
            TestPasswords.Strong,
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Scrypt,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Scrypt),
                CompressionMode.Full
            ),
            progress,
            TestContext.Current.CancellationToken
        );
        _ = fixture.Engine.DidNotReceive().CreateAsync(
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<ManifestHeader>(),
            Arg.Any<IProgress<BackupStatus>>(),
            Arg.Any<CancellationToken>()
        );
    }

    [Fact]
    internal async Task PathsReachTheEngineNormalized()
    {
        var fixture = new Fixture();
        var request = Create() with
        {
            SourcePath = " \"" + Path.Join(Source, "sub", "..") + "\" ",
            DestinationPath = Path.Join(Destination, ".", "x", ".."),
        };

        _ = await fixture.Operations.CreateAsync(request, cancellationToken: TestContext.Current.CancellationToken);

        _ = fixture.Scoped.Received(1).CreateAsync(
            Source,
            Destination,
            Arg.Any<string>(),
            Arg.Any<ManifestHeader>(),
            Arg.Any<IProgress<BackupStatus>>(),
            Arg.Any<CancellationToken>()
        );
    }

    [Fact]
    internal async Task WithoutAProgressSinkTheEngineReportsIntoTheVoid()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);

        _ = await fixture.Operations.UpdateAsync(Update(proceed: true), null, TestContext.Current.CancellationToken);

        _ = fixture.Scoped.Received(1).UpdateAsync(
            Source,
            Destination,
            TestPasswords.Strong,
            NullProgress<BackupStatus>.Instance,
            TestContext.Current.CancellationToken
        );
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("restore")]
    internal async Task ValidationErrorsStopTheOperationBeforeAnythingIsTouched(string operation)
    {
        LocalizableMessage[] errors =
        [
            MessageAssert.Message(MessageCode.PasswordTooShort),
            MessageAssert.Message(MessageCode.DestinationIsFile),
        ];
        var fixture = new Fixture { ValidationErrors = errors };

        var result = await fixture.RunAsync(operation);

        Assert.False(result.IsSuccess);
        MessageAssert.Equal(errors, result.Errors);
        Assert.Empty(fixture.Scoped.ReceivedCalls());
        Assert.Equal(0, fixture.FileSystem.CountOf(FileOperation.CreateDirectory));
        _ = fixture.Locks.DidNotReceive().AcquireExclusiveLock(Arg.Any<string>());
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("restore")]
    internal async Task WarningsTheUserHasNotAcceptedComeBackForConfirmationInsteadOfRunning(string operation)
    {
        LocalizableMessage[] warnings = [MessageAssert.Message(MessageCode.WeakPasswordWarning)];
        var fixture = new Fixture { ValidationWarnings = warnings };

        var result = await fixture.RunAsync(operation);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.NeedsWarningConfirmation);
        MessageAssert.Equal(warnings, result.Value.PendingWarnings);
        Assert.Equal(0, fixture.FileSystem.CountOf(FileOperation.CreateDirectory));
        _ = fixture.Locks.DidNotReceive().AcquireExclusiveLock(Arg.Any<string>());
        Assert.False(fixture.EngineRan);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("restore")]
    internal async Task ARequestThatProceedsPastWarningsIsNeitherWarnedNorPreviewed(string operation)
    {
        var fixture = new Fixture { ValidationWarnings = [MessageAssert.Message(MessageCode.WeakPasswordWarning)] };
        _ = fixture.FileSystem.AddDirectory(Destination);

        var result = await fixture.RunAsync(operation, proceed: true);

        Assert.Same(fixture.EngineResult, result.Value.Completion);
        _ = fixture.Scoped.DidNotReceive().PreviewUpdateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        _ = fixture.Scoped.DidNotReceive().PreviewRestoreAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task ACreateCreatesItsDestinationAndHoldsTheBackupLockWhileTheEngineRuns()
    {
        var fixture = new Fixture();
        var lockHeldDuringRun = false;
        fixture.OnRun = () =>
        {
            lockHeldDuringRun = fixture.LockHandle.ReceivedCalls().Any() is false;
            Assert.True(fixture.FileSystem.DirectoryExists(Destination));
        };

        var result = await fixture.RunAsync("create");

        Assert.True(result.IsSuccess);
        Assert.True(lockHeldDuringRun);
        _ = fixture.Locks.Received(1).AcquireExclusiveLock(Path.Join(Destination, BackupConstants.LockFileName));
        fixture.LockHandle.Received(1).Dispose();
        Assert.True(fixture.FileSystem.DirectoryExists(Destination));
    }

    [Fact]
    internal async Task AnUpdateHoldsTheLockOfTheBackupItUpdates()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);

        _ = await fixture.RunAsync("update");

        _ = fixture.Locks.Received(1).AcquireExclusiveLock(Path.Join(Destination, BackupConstants.LockFileName));
        fixture.LockHandle.Received(1).Dispose();
    }

    [Fact]
    internal async Task TheLockIsReleasedWhenTheEngineThrows()
    {
        var fixture = new Fixture { OnRun = () => throw new InvalidOperationException("engine failure") };

        var result = await fixture.RunAsync("create");

        MessageAssert.Equal([MessageAssert.Message(MessageCode.UnexpectedErrorFormat, "engine failure")], result.Errors);
        fixture.LockHandle.Received(1).Dispose();
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    internal async Task ABackupLockedByAnotherProcessIsInUse(string operation)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);
        _ = fixture.Locks.AcquireExclusiveLock(Arg.Any<string>()).Throws(new IOException("locked", unchecked((int)0x80070020)));

        var result = await fixture.RunAsync(operation);

        MessageAssert.Codes([MessageCode.BackupInUse], result.Errors);
        Assert.False(fixture.EngineRan);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    internal async Task ALockFileThatCannotBeWrittenIsReportedWithItsReasonInsteadOfAsABackupInUse(string operation)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);
        _ = fixture.Locks.AcquireExclusiveLock(Arg.Any<string>()).Throws(new IOException("full", unchecked((int)0x80070070)));

        var result = await fixture.RunAsync(operation);

        MessageAssert.Equal(
            [
                MessageAssert.Message(
                    MessageCode.DestinationInvalidFormat,
                    MessageAssert.Message(MessageCode.ReasonDiskFull)
                ),
            ],
            result.Errors
        );
        Assert.False(fixture.EngineRan);
    }

    [Fact]
    internal async Task ALockFileThatIsALinkIsRefused()
    {
        var fixture = new Fixture();
        _ = fixture.Locks.AcquireExclusiveLock(Arg.Any<string>()).Throws(new InvalidDataException("link"));

        var result = await fixture.RunAsync("create");

        MessageAssert.Codes([MessageCode.BackupLockIsLink], result.Errors);
        Assert.False(fixture.EngineRan);
        Assert.False(fixture.FileSystem.DirectoryExists(Destination));
    }

    [Fact]
    internal async Task ARestoreOnlyChecksThatNoCreateOrUpdateHoldsTheBackup()
    {
        var fixture = new Fixture();

        var result = await fixture.RunAsync("restore");

        Assert.True(result.IsSuccess);
        _ = fixture.Locks.Received(1).IsLockHeld(Path.Join(Source, BackupConstants.LockFileName));
        _ = fixture.Locks.DidNotReceive().AcquireExclusiveLock(Arg.Any<string>());
    }

    [Fact]
    internal async Task ARestoreOfABackupBeingModifiedIsRefused()
    {
        var fixture = new Fixture();
        _ = fixture.Locks.IsLockHeld(Path.Join(Source, BackupConstants.LockFileName)).Returns(true);

        var result = await fixture.RunAsync("restore");

        MessageAssert.Codes([MessageCode.BackupInUse], result.Errors);
        Assert.False(fixture.EngineRan);
    }

    [Fact]
    internal async Task AnUpdateNeedsAnExistingBackupFolder()
    {
        var fixture = new Fixture();

        var result = await fixture.RunAsync("update", proceed: true);

        MessageAssert.Codes([MessageCode.BackupDestinationMustExist], result.Errors);
        Assert.False(fixture.EngineRan);
        Assert.False(fixture.FileSystem.DirectoryExists(Destination));
    }

    [Theory]
    [InlineData(false, MessageCode.SourcePathNotExist)]
    [InlineData(true, MessageCode.SourceMustBeDirectory)]
    internal async Task ASourceThatChangedAfterValidationIsReported(bool replacedByFile, MessageCode expected)
    {
        var fixture = new Fixture(withSource: false);

        if (replacedByFile)
        {
            _ = fixture.FileSystem.AddFile(Source, [1]);
        }

        var result = await fixture.RunAsync("create", proceed: true);

        MessageAssert.Codes([expected], result.Errors);
        Assert.False(fixture.EngineRan);
        Assert.False(fixture.FileSystem.DirectoryExists(Destination));
    }

    [Fact]
    internal async Task AnEngineFailureIsReportedWithItsErrorsAndTheFolderTheCreateMadeIsRemoved()
    {
        var fixture = new Fixture
        {
            EngineOutcome = Result<BackupResult>.Failure(
                MessageAssert.Message(MessageCode.AllFilesFailed),
                MessageAssert.Message(MessageCode.FileBackupErrorFormat, "a.txt")
            ),
        };

        var result = await fixture.RunAsync("create");

        MessageAssert.Codes([MessageCode.AllFilesFailed, MessageCode.FileBackupErrorFormat], result.Errors);
        Assert.False(fixture.FileSystem.DirectoryExists(Destination));
    }

    [Fact]
    internal async Task AFolderTheFailedCreateFilledIsKept()
    {
        var fixture = new Fixture { EngineOutcome = Result<BackupResult>.Failure(MessageCode.AllFilesFailed) };
        fixture.OnRun = () => fixture.FileSystem.AddFile(Path.Join(Destination, "left.tmp"), [1]);

        _ = await fixture.RunAsync("create");

        Assert.Equal(["left.tmp"], fixture.FileSystem.FileNamesIn(Destination));
    }

    [Fact]
    internal async Task AFolderThatExistedBeforeTheFailedCreateIsKept()
    {
        var fixture = new Fixture { EngineOutcome = Result<BackupResult>.Failure(MessageCode.AllFilesFailed) };
        _ = fixture.FileSystem.AddDirectory(Destination);

        _ = await fixture.RunAsync("create");

        Assert.True(fixture.FileSystem.DirectoryExists(Destination));
        Assert.Equal(0, fixture.FileSystem.CountOf(FileOperation.DeleteDirectory));
    }

    [Fact]
    internal async Task AFolderThatCannotBeRemovedAfterAFailureDoesNotHideTheFailure()
    {
        var fixture = new Fixture { EngineOutcome = Result<BackupResult>.Failure(MessageCode.AllFilesFailed) };
        fixture.FileSystem.Fault = (operation, _) => operation is FileOperation.DeleteDirectory ? new IOException("busy") : null;

        var result = await fixture.RunAsync("create");

        MessageAssert.Codes([MessageCode.AllFilesFailed], result.Errors);
        Assert.True(fixture.FileSystem.DirectoryExists(Destination));
    }

    [Fact]
    internal async Task ADestinationThatCannotBeWrittenIsReportedAsAccessDenied()
    {
        var fixture = new Fixture();
        fixture.FileSystem.Fault = (operation, _) =>
            operation is FileOperation.CreateDirectory ? new UnauthorizedAccessException("denied") : null;

        var result = await fixture.RunAsync("create");

        MessageAssert.Codes([MessageCode.DestinationAccessDenied], result.Errors);
        Assert.False(fixture.EngineRan);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("restore")]
    internal async Task AnAccessDeniedDuringTheRunIsReportedAsSuch(string operation)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);
        fixture.OnRun = () => throw new UnauthorizedAccessException("no");

        var result = await fixture.RunAsync(operation);

        MessageAssert.Codes([MessageCode.DestinationAccessDenied], result.Errors);
    }

    [Fact]
    internal async Task CancellationPropagatesAndStillRemovesTheFolderTheCreateMade()
    {
        var fixture = new Fixture { OnRun = () => throw new OperationCanceledException() };

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.RunAsync("create"));

        Assert.False(fixture.FileSystem.DirectoryExists(Destination));
        fixture.LockHandle.Received(1).Dispose();
    }

    [Fact]
    internal async Task AFailedUpdatePreviewStopsTheUpdateWithItsErrors()
    {
        var fixture = new Fixture
        {
            UpdatePreview = Result<BackupPreview>.Failure(MessageCode.InvalidPassword),
        };
        _ = fixture.FileSystem.AddDirectory(Destination);

        var result = await fixture.RunAsync("update");

        MessageAssert.Codes([MessageCode.InvalidPassword], result.Errors);
        Assert.False(fixture.EngineRan);
        _ = fixture.Scoped.Received(1).PreviewUpdateAsync(Source, Destination, TestPasswords.Strong, Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task AFailedRestorePreviewStopsTheRestoreWithItsErrors()
    {
        var fixture = new Fixture
        {
            RestorePreview = Result<BackupPreview>.Failure(MessageCode.ManifestRequiredForDecryption),
        };

        var result = await fixture.RunAsync("restore");

        MessageAssert.Codes([MessageCode.ManifestRequiredForDecryption], result.Errors);
        Assert.False(fixture.EngineRan);
        _ = fixture.Scoped.Received(1).PreviewRestoreAsync(Source, TestPasswords.Strong, Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task APreviewThatThrowsIsSkippedAndTheOperationRuns()
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddDirectory(Destination);
        _ = fixture.Scoped.PreviewUpdateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("unreadable"));

        var result = await fixture.RunAsync("update");

        Assert.Same(fixture.EngineResult, result.Value.Completion);
    }

    [Fact]
    internal async Task CancellingThePreviewCancelsTheOperation()
    {
        var fixture = new Fixture();
        _ = fixture.Scoped.PreviewRestoreAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.RunAsync("restore"));

        Assert.False(fixture.EngineRan);
    }

    [Fact]
    internal async Task ACreateIsNeverPreviewed()
    {
        var fixture = new Fixture();

        _ = await fixture.RunAsync("create");

        _ = fixture.Scoped.DidNotReceive().PreviewUpdateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        _ = fixture.Scoped.DidNotReceive().PreviewRestoreAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task AnUpdateSharingNoFileWithTheBackupAsksForConfirmationAfterTheValidatorWarnings()
    {
        var fixture = new Fixture
        {
            UpdatePreview = Result<BackupPreview>.Success(new BackupPreview(3, 30, 0, ["a", "b", "c"], 0)),
            ValidationWarnings = [MessageAssert.Message(MessageCode.SourceLinksSkippedFormat, 1, PathSample.Of(["l"]))],
        };
        _ = fixture.FileSystem.AddDirectory(Destination);

        var result = await fixture.RunAsync("update");

        MessageAssert.Equal(
            [
                MessageAssert.Message(MessageCode.SourceLinksSkippedFormat, 1, PathSample.Of(["l"])),
                MessageAssert.Message(MessageCode.UpdateSourceMismatchFormat, 3),
            ],
            result.Value.PendingWarnings
        );
        Assert.False(fixture.EngineRan);
    }

    [Fact]
    internal async Task AnUpdateThatRemovesFilesFromTheBackupNamesThem()
    {
        var removed = new[] { "a", "b", "c", "d", "e", "f" };
        var fixture = new Fixture { UpdatePreview = Result<BackupPreview>.Success(new BackupPreview(8, 80, 2, removed, 0)) };
        _ = fixture.FileSystem.AddDirectory(Destination);

        var result = await fixture.RunAsync("update");

        MessageAssert.Equal(
            [MessageAssert.Message(MessageCode.UpdateRemovesFilesFormat, 6, PathSample.Of(removed))],
            result.Value.PendingWarnings
        );
    }

    [Fact]
    internal async Task AnEmptyBackupIsNoSourceMismatch()
    {
        var fixture = new Fixture { UpdatePreview = Result<BackupPreview>.Success(new BackupPreview(0, 0, 0, [], 0)) };
        _ = fixture.FileSystem.AddDirectory(Destination);

        var result = await fixture.RunAsync("update");

        Assert.Same(fixture.EngineResult, result.Value.Completion);
    }

    [Theory]
    [InlineData(1199, true)]
    [InlineData(1200, false)]
    [InlineData(-1, false)]
    internal async Task AnUpdateWarnsWhenTheDriveCannotHoldTheChangedData(long available, bool warns)
    {
        var fixture = new Fixture { UpdatePreview = Result<BackupPreview>.Success(new BackupPreview(2, 5000, 2, [], 1000)) };
        _ = fixture.FileSystem.AddDirectory(Destination);
        _ = fixture.Storage.GetAvailableFreeSpace(Destination).Returns(available);

        var result = await fixture.RunAsync("update");

        if (warns)
        {
            MessageAssert.Equal(
                [MessageAssert.Message(MessageCode.LowDiskSpaceFormat, new ByteCount(1199), new ByteCount(1200))],
                result.Value.PendingWarnings
            );
        }
        else
        {
            Assert.Same(fixture.EngineResult, result.Value.Completion);
        }
    }

    [Fact]
    internal async Task ARestoreWarnsWhenTheDestinationDriveCannotHoldEveryFile()
    {
        var fixture = new Fixture { RestorePreview = Result<BackupPreview>.Success(new BackupPreview(2, 5000, 2, [], 0)) };
        _ = fixture.Storage.GetAvailableFreeSpace(Destination).Returns(4999);

        var result = await fixture.RunAsync("restore");

        MessageAssert.Equal(
            [MessageAssert.Message(MessageCode.LowDiskSpaceFormat, new ByteCount(4999), new ByteCount(5000))],
            result.Value.PendingWarnings
        );
        _ = fixture.Storage.Received().GetPathRoot(Destination);
    }

    [Theory]
    [InlineData(5000, true)]
    [InlineData(0, false)]
    internal async Task ARestoreAsksFirstWhenTheFreeSpaceForItsFilesCannotBeRead(long totalBytes, bool asks)
    {
        var fixture = new Fixture { RestorePreview = Result<BackupPreview>.Success(new BackupPreview(2, totalBytes, 2, [], 0)) };
        _ = fixture.Storage.GetAvailableFreeSpace(Destination).Returns(-1);

        var result = await fixture.RunAsync("restore");

        if (asks)
        {
            MessageAssert.Equal(
                [MessageAssert.Message(MessageCode.UnknownDiskSpaceFormat, new ByteCount(5000))],
                result.Value.PendingWarnings
            );
            Assert.Null(result.Value.Completion);
        }
        else
        {
            Assert.Same(fixture.EngineResult, result.Value.Completion);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("root", false)]
    internal async Task FreeSpaceIsOnlyCheckedOnADriveThatIsKnownAndReady(string? root, bool ready)
    {
        var fixture = new Fixture { RestorePreview = Result<BackupPreview>.Success(new BackupPreview(2, 5000, 2, [], 0)) };
        _ = fixture.Storage.GetPathRoot(Arg.Any<string>()).Returns(root);
        _ = fixture.Storage.IsDriveReady(Arg.Any<string>()).Returns(ready);
        _ = fixture.Storage.GetAvailableFreeSpace(Arg.Any<string>()).Returns(0);

        var result = await fixture.RunAsync("restore");

        Assert.Same(fixture.EngineResult, result.Value.Completion);
        _ = fixture.Storage.DidNotReceive().GetAvailableFreeSpace(Arg.Any<string>());
    }

    [Fact]
    internal async Task EveryStepOfACallSharesOneScopeHoldingTheValidatedWalk()
    {
        var fixture = new Fixture();
        var snapshot = new SourceSnapshot([], [], [], [], [], [], [], [], []);
        var scan = Substitute.For<IDirectoryScanService>();
        SourceSnapshot? seenByRun = null;
        var request = Create();
        fixture.OnAnalyze = scope => scope.KeepSourceSnapshot(Source, snapshot);
        fixture.OnRunAsync = async () =>
            seenByRun = await Assert.Single(fixture.Scopes).ScanSourceAsync(scan, Source, TestContext.Current.CancellationToken);

        _ = await fixture.Operations.CreateAsync(request, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Same(snapshot, seenByRun);
        Assert.Empty(scan.ReceivedCalls());
        _ = fixture.Validator.Received(1).AnalyzeAsync(request, fixture.Scopes[0], TestContext.Current.CancellationToken);
    }

    [Fact]
    internal async Task KeysThePreviewDerivedAreWipedBeforeTheUserIsAskedToConfirm()
    {
        var fixture = new Fixture { UpdatePreview = Result<BackupPreview>.Success(new BackupPreview(3, 30, 0, ["a"], 0)) };
        _ = fixture.FileSystem.AddDirectory(Destination);
        var keys = TrackedKeys.Create();
        var preamble = new ManifestPreamble(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
            new byte[16],
            [],
            []
        );
        fixture.OnPreview = scope => scope.KeepKeys(preamble, TestPasswords.Strong, keys);

        var result = await fixture.RunAsync("update");

        Assert.True(result.Value.NeedsWarningConfirmation);
        Assert.True(TrackedKeys.IsWiped(keys));
    }

    [Fact]
    internal async Task AVerifyRunsTheUnscopedEngineOnTheNormalizedBackupPath()
    {
        var fixture = new Fixture();
        var progress = new RecordingProgress<BackupStatus>();

        var result = await fixture.Operations.VerifyAsync(
            new VerifyBackupRequest("\"" + Source + "\"", TestPasswords.Weak),
            progress,
            TestContext.Current.CancellationToken
        );

        Assert.Same(fixture.EngineResult, result.Value.Completion);
        _ = fixture.Engine.Received(1).VerifyAsync(Source, TestPasswords.Weak, progress, TestContext.Current.CancellationToken);
        _ = fixture.Engine.DidNotReceive().WithScope(Arg.Any<OperationScope>());
        Assert.Empty(fixture.Validator.ReceivedCalls());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    internal async Task AVerifyRequiresAPassword(string password)
    {
        var fixture = new Fixture();

        var result = await fixture.Operations.VerifyAsync(
            new VerifyBackupRequest(Source, password),
            cancellationToken: TestContext.Current.CancellationToken
        );

        MessageAssert.Codes([MessageCode.PasswordRequired], result.Errors);
        Assert.Empty(fixture.Engine.ReceivedCalls());
    }

    [Fact]
    internal async Task AVerifyOfAnUnusablePathReportsWhy()
    {
        var fixture = new Fixture();

        var result = await fixture.Operations.VerifyAsync(
            new VerifyBackupRequest("relative", TestPasswords.Strong),
            cancellationToken: TestContext.Current.CancellationToken
        );

        MessageAssert.Equal([MessageAssert.Message(MessageCode.PathMustBeAbsoluteFormat, "relative")], result.Errors);
    }

    [Theory]
    [InlineData("missing", MessageCode.SourcePathNotExist)]
    [InlineData("file", MessageCode.SourceMustBeDirectory)]
    [InlineData("", MessageCode.SourcePathNotExist)]
    internal async Task AVerifyNeedsAnExistingFolder(string name, MessageCode expected)
    {
        var fixture = new Fixture();
        _ = fixture.FileSystem.AddFile(TestPaths.Combine("file"), [1]);
        var path = name.Length is 0 ? string.Empty : TestPaths.Combine(name);

        var result = await fixture.Operations.VerifyAsync(
            new VerifyBackupRequest(path, TestPasswords.Strong),
            cancellationToken: TestContext.Current.CancellationToken
        );

        MessageAssert.Codes([expected], result.Errors);
    }

    [Fact]
    internal async Task AVerifyOfABackupBeingModifiedIsRefused()
    {
        var fixture = new Fixture();
        _ = fixture.Locks.IsLockHeld(Path.Join(Source, BackupConstants.LockFileName)).Returns(true);

        var result = await fixture.Operations.VerifyAsync(
            new VerifyBackupRequest(Source, TestPasswords.Strong),
            cancellationToken: TestContext.Current.CancellationToken
        );

        MessageAssert.Codes([MessageCode.BackupInUse], result.Errors);
        Assert.False(fixture.EngineRan);
    }

    [Fact]
    internal async Task AVerifyMapsTheEngineOutcome()
    {
        var fixture = new Fixture { EngineOutcome = Result<BackupResult>.Failure(MessageCode.VerifyInvalidPassword) };

        var result = await fixture.Operations.VerifyAsync(
            new VerifyBackupRequest(Source, TestPasswords.Strong),
            cancellationToken: TestContext.Current.CancellationToken
        );

        MessageAssert.Codes([MessageCode.VerifyInvalidPassword], result.Errors);
    }

    [Fact]
    internal async Task AVerifyReportsAnUnexpectedFailureAndLetsCancellationThrough()
    {
        var fixture = new Fixture();
        fixture.OnRun = () => throw new InvalidDataException("broken");

        var result = await fixture.Operations.VerifyAsync(
            new VerifyBackupRequest(Source, TestPasswords.Strong),
            cancellationToken: TestContext.Current.CancellationToken
        );

        MessageAssert.Equal([MessageAssert.Message(MessageCode.UnexpectedErrorFormat, "broken")], result.Errors);

        fixture.OnRun = () => throw new OperationCanceledException();

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => fixture.Operations.VerifyAsync(
                new VerifyBackupRequest(Source, TestPasswords.Strong),
                cancellationToken: TestContext.Current.CancellationToken
            )
        );
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("   ")]
    [InlineData("\0")]
    internal async Task AFolderThatCannotBeNormalizedIsNotFound(string path)
    {
        var fixture = new Fixture();

        var kind = await fixture.Operations.DetectManifestKindAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(ManifestKind.PathNotFound, kind);
        Assert.Empty(fixture.Manifests.ReceivedCalls());
    }

    [Fact]
    internal async Task TheManifestKindComesFromTheManifestServiceForTheNormalizedPath()
    {
        var fixture = new Fixture();
        _ = fixture.Manifests.DetectManifestKindAsync(Source, Arg.Any<CancellationToken>()).Returns(ManifestKind.Unsupported);

        var kind = await fixture.Operations.DetectManifestKindAsync(" \"" + Source + "\" ", TestContext.Current.CancellationToken);

        Assert.Equal(ManifestKind.Unsupported, kind);
    }

    [Fact]
    internal async Task TheProbeDoesNotRunOnTheContextThatAsksForIt()
    {
        var fixture = new Fixture();
        var context = new ManualSynchronizationContext();
        SynchronizationContext? seenByProbe = context;
        _ = fixture.Manifests.DetectManifestKindAsync(Source, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            seenByProbe = SynchronizationContext.Current;
            return ManifestKind.Encrypted;
        });

        var detection = SynchronizationContexts.RunWithin(
            context,
            () => fixture.Operations.DetectManifestKindAsync(Source, TestContext.Current.CancellationToken)
        );
        await context.DrainUntilCompletedAsync(detection);

        Assert.Null(seenByProbe);
        Assert.Equal(ManifestKind.Encrypted, await detection);
    }

    [Fact]
    internal async Task AProbeThatFailsReadsAsAMissingManifest()
    {
        var fixture = new Fixture();
        _ = fixture.Manifests.DetectManifestKindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new UnauthorizedAccessException());

        Assert.Equal(
            ManifestKind.Missing,
            await fixture.Operations.DetectManifestKindAsync(Source, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task CancellingTheProbeCancelsTheInspection()
    {
        var fixture = new Fixture();
        _ = fixture.Manifests.DetectManifestKindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => fixture.Operations.DetectManifestKindAsync(Source, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task MissingRequestsAreRejected()
    {
        var operations = new Fixture().Operations;
        var token = TestContext.Current.CancellationToken;

        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => operations.CreateAsync(null!, null, token));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => operations.UpdateAsync(null!, null, token));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => operations.RestoreAsync(null!, null, token));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => operations.VerifyAsync(null!, null, token));
    }

    private static CreateBackupRequest Create(bool proceed = false)
    {
        return new CreateBackupRequest(
            Source,
            Destination,
            TestPasswords.Strong,
            TestPasswords.Strong,
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id,
            ProceedOnWarnings: proceed
        );
    }

    private static UpdateBackupRequest Update(bool proceed = false)
    {
        return new UpdateBackupRequest(Source, Destination, TestPasswords.Strong, proceed);
    }

    private static RestoreBackupRequest Restore(bool proceed = false)
    {
        return new RestoreBackupRequest(Source, Destination, TestPasswords.Strong, proceed);
    }

    /// <summary>
    /// The operations under test over an in-memory file system and substituted collaborators, set up so that
    /// every step succeeds unless a test says otherwise.
    /// </summary>
    private sealed class Fixture
    {
        public Fixture(bool withSource = true)
        {
            if (withSource)
            {
                _ = this.FileSystem.AddFile(Path.Join(Source, "a.txt"), [1]);
            }
            else
            {
                _ = this.FileSystem.AddDirectory(TestPaths.Root);
            }

            _ = this.Validator.AnalyzeAsync(Arg.Any<BackupRequest>(), Arg.Any<OperationScope>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    this.OnAnalyze?.Invoke(call.Arg<OperationScope>());
                    return (this.ValidationErrors, this.ValidationWarnings);
                });

            _ = this.Engine.WithScope(Arg.Any<OperationScope>()).Returns(call =>
            {
                this.Scopes.Add(call.Arg<OperationScope>());
                return this.Scoped;
            });

            _ = this.Scoped.CreateAsync(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<ManifestHeader>(),
                    Arg.Any<IProgress<BackupStatus>>(),
                    Arg.Any<CancellationToken>()
                )
                .Returns(_ => this.RunEngineAsync());
            _ = this.Scoped.UpdateAsync(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<IProgress<BackupStatus>>(),
                    Arg.Any<CancellationToken>()
                )
                .Returns(_ => this.RunEngineAsync());
            _ = this.Scoped.RestoreAsync(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<IProgress<BackupStatus>>(),
                    Arg.Any<CancellationToken>()
                )
                .Returns(_ => this.RunEngineAsync());
            _ = this.Engine.VerifyAsync(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<IProgress<BackupStatus>>(),
                    Arg.Any<CancellationToken>()
                )
                .Returns(_ => this.RunEngineAsync());
            _ = this.Scoped.PreviewUpdateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    this.OnPreview?.Invoke(this.Scopes[^1]);
                    return this.UpdatePreview;
                });
            _ = this.Scoped.PreviewRestoreAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(_ => this.RestorePreview);

            _ = this.Storage.GetPathRoot(Arg.Any<string>()).Returns(TestPaths.SystemRoot);
            _ = this.Storage.IsDriveReady(Arg.Any<string>()).Returns(true);
            _ = this.Storage.GetAvailableFreeSpace(Arg.Any<string>()).Returns(long.MaxValue);

            _ = this.Locks.AcquireExclusiveLock(Arg.Any<string>()).Returns(this.LockHandle);

            this.Operations = new BackupOperations(
                this.Validator,
                this.FileSystem,
                this.Locks,
                this.Engine,
                this.Storage,
                this.Manifests
            );
        }

        public InMemoryFileSystem FileSystem { get; } = new();

        public IBackupRequestValidator Validator { get; } = Substitute.For<IBackupRequestValidator>();

        public IFileLockService Locks { get; } = Substitute.For<IFileLockService>();

        public IDisposable LockHandle { get; } = Substitute.For<IDisposable>();

        public IChunkedBackupService Engine { get; } = Substitute.For<IChunkedBackupService>();

        public IChunkedBackupService Scoped { get; } = Substitute.For<IChunkedBackupService>();

        public ISystemStorageService Storage { get; } = Substitute.For<ISystemStorageService>();

        public IManifestService Manifests { get; } = Substitute.For<IManifestService>();

        public List<OperationScope> Scopes { get; } = [];

        public IReadOnlyList<LocalizableMessage> ValidationErrors { get; set; } = [];

        public IReadOnlyList<LocalizableMessage> ValidationWarnings { get; set; } = [];

        public BackupResult EngineResult { get; } = new(TimeSpan.FromSeconds(1), 10, 1, 1);

        public Result<BackupResult>? EngineOutcome { get; set; }

        public Result<BackupPreview> UpdatePreview { get; set; } =
            Result<BackupPreview>.Success(new BackupPreview(1, 10, 1, [], 0));

        public Result<BackupPreview> RestorePreview { get; set; } =
            Result<BackupPreview>.Success(new BackupPreview(1, 10, 1, [], 0));

        public Action? OnRun { get; set; }

        public Func<Task>? OnRunAsync { get; set; }

        public Action<OperationScope>? OnAnalyze { get; set; }

        public Action<OperationScope>? OnPreview { get; set; }

        public bool EngineRan { get; private set; }

        public BackupOperations Operations { get; }

        public Task<Result<BackupOutcome>> RunAsync(string operation, bool proceed = false)
        {
            var token = TestContext.Current.CancellationToken;

            return operation switch
            {
                "create" => this.Operations.CreateAsync(Create(proceed), null, token),
                "update" => this.Operations.UpdateAsync(Update(proceed), null, token),
                "restore" => this.Operations.RestoreAsync(Restore(proceed), null, token),
                _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
            };
        }

        private async Task<Result<BackupResult>> RunEngineAsync()
        {
            this.EngineRan = true;
            this.OnRun?.Invoke();

            if (this.OnRunAsync is { } onRunAsync)
            {
                await onRunAsync();
            }

            return this.EngineOutcome ?? Result<BackupResult>.Success(this.EngineResult);
        }
    }
}
