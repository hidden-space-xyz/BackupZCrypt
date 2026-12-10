using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="OperationScope"/>: the walk of a source is reused only for the same path,
/// derived keys are reused only for the very header and password they were derived for, and every
/// key the scope holds is wiped once it is replaced or the scope is disposed of.
/// </summary>
public sealed class OperationScopeTests
{
    /// <summary>
    /// The normalized source path the walks in these tests are made of.
    /// </summary>
    private static readonly string SourcePath = Path.Join(Path.GetTempPath(), "bzc-scope-source");

    [Fact]
    internal async Task ScanSource_SamePathTwice_WalksOnceAndReturnsTheSameWalk()
    {
        var scanner = Scanner();
        using OperationScope scope = new();

        var first = await scope.ScanSourceAsync(scanner, SourcePath, TestContext.Current.CancellationToken);
        var second = await scope.ScanSourceAsync(scanner, SourcePath, TestContext.Current.CancellationToken);

        Assert.Same(first, second);
        _ = await scanner.Received(1).ScanDirectoryAsync(SourcePath, Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task ScanSource_WalkKeptByAnEarlierStep_IsUsedWithoutWalking()
    {
        var scanner = Scanner();
        using OperationScope scope = new();
        var kept = await SourceScanner.ScanAsync(Scanner(), SourcePath, TestContext.Current.CancellationToken);
        scope.KeepSourceSnapshot(SourcePath, kept!);

        var walk = await scope.ScanSourceAsync(scanner, SourcePath, TestContext.Current.CancellationToken);

        Assert.Same(kept, walk);
        _ = await scanner.DidNotReceiveWithAnyArgs().ScanDirectoryAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    internal async Task ScanSource_AnotherPath_WalksThatPath()
    {
        var scanner = Scanner();
        var otherPath = Path.Join(Path.GetTempPath(), "bzc-scope-other");
        _ = scanner.ScanDirectoryAsync(otherPath, Arg.Any<CancellationToken>()).Returns(new DirectoryScan([], [], [], []));
        using OperationScope scope = new();
        _ = await scope.ScanSourceAsync(scanner, SourcePath, TestContext.Current.CancellationToken);

        _ = await scope.ScanSourceAsync(scanner, otherPath, TestContext.Current.CancellationToken);

        _ = await scanner.Received(1).ScanDirectoryAsync(otherPath, Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task ScanSource_SourceThatDoesNotExist_IsReportedAndNotRemembered()
    {
        var scanner = Substitute.For<IDirectoryScanService>();
        _ = scanner
            .ScanDirectoryAsync(SourcePath, Arg.Any<CancellationToken>())
            .Returns<DirectoryScan>(_ => throw new DirectoryNotFoundException());
        using OperationScope scope = new();

        var first = await scope.ScanSourceAsync(scanner, SourcePath, TestContext.Current.CancellationToken);
        var second = await scope.ScanSourceAsync(scanner, SourcePath, TestContext.Current.CancellationToken);

        Assert.Multiple(() => Assert.Null(first), () => Assert.Null(second));
        _ = await scanner.Received(2).ScanDirectoryAsync(SourcePath, Arg.Any<CancellationToken>());
    }

    [Fact]
    internal void FindKeys_SameHeaderAndPassword_ReturnsTheKeptKeys()
    {
        using OperationScope scope = new();
        var keys = Keys();
        scope.KeepKeys(Preamble(), "password", keys);

        Assert.Same(keys, scope.FindKeys(Preamble(), "password"));
    }

    [Fact]
    internal void FindKeys_AnythingTheKeysDependOnDiffers_ReturnsNothing()
    {
        using OperationScope scope = new();
        scope.KeepKeys(Preamble(), "password", Keys());
        var preamble = Preamble();

        Assert.Multiple(
            () => Assert.Null(scope.FindKeys(preamble, "another password")),
            () => Assert.Null(scope.FindKeys(preamble with { MasterSalt = Salt(9) }, "password")),
            () => Assert.Null(scope.FindKeys(preamble with { Algorithm = EncryptionAlgorithm.XChaCha20Poly1305 }, "password")),
            () => Assert.Null(scope.FindKeys(preamble with { KeyDerivation = (KeyDerivationAlgorithm)7 }, "password")),
            () => Assert.Null(
                scope.FindKeys(
                    preamble with { KeyDerivationParameters = new KeyDerivationParameters(128 * 1024, 4) },
                    "password"
                )
            )
        );
    }

    [Fact]
    internal void FindKeys_NothingKept_ReturnsNothing()
    {
        using OperationScope scope = new();

        Assert.Null(scope.FindKeys(Preamble(), "password"));
    }

    [Fact]
    internal void KeepKeys_ReplacingKeptKeys_WipesTheReplacedOnes()
    {
        using OperationScope scope = new();
        var (first, firstKeys) = RecordedKeys();
        var (second, secondKeys) = RecordedKeys();

        scope.KeepKeys(Preamble(), "password", firstKeys);
        scope.KeepKeys(Preamble(), "password", secondKeys);

        Assert.Multiple(
            () => Assert.True(first.All(static key => key.IsDisposed)),
            () => Assert.DoesNotContain(second, static key => key.IsDisposed),
            () => Assert.Same(secondKeys, scope.FindKeys(Preamble(), "password"))
        );
    }

    [Fact]
    internal void KeepKeys_TheKeysAlreadyKept_AreNotWiped()
    {
        using OperationScope scope = new();
        var (recorded, keys) = RecordedKeys();

        scope.KeepKeys(Preamble(), "password", keys);
        scope.KeepKeys(Preamble(), "password", keys);

        Assert.DoesNotContain(recorded, static key => key.IsDisposed);
    }

    [Fact]
    internal void Dispose_WipesTheKeptKeysAndKeysKeptAfterwardsAreWipedAtOnce()
    {
        OperationScope scope = new();
        var (kept, keptKeys) = RecordedKeys();
        var (late, lateKeys) = RecordedKeys();
        scope.KeepKeys(Preamble(), "password", keptKeys);

        scope.Dispose();
        scope.KeepKeys(Preamble(), "password", lateKeys);

        Assert.Multiple(
            () => Assert.True(kept.All(static key => key.IsDisposed)),
            () => Assert.True(late.All(static key => key.IsDisposed)),
            () => Assert.Null(scope.FindKeys(Preamble(), "password"))
        );
    }

    /// <summary>
    /// Creates a walker that finds one file below <see cref="SourcePath"/>.
    /// </summary>
    /// <returns>The substituted walker.</returns>
    private static IDirectoryScanService Scanner()
    {
        var scanner = Substitute.For<IDirectoryScanService>();
        _ = scanner
            .ScanDirectoryAsync(SourcePath, Arg.Any<CancellationToken>())
            .Returns(new DirectoryScan([new ScannedFile(Path.Join(SourcePath, "a.txt"), 3, DateTime.UnixEpoch)], [], [], []));
        return scanner;
    }

    /// <summary>
    /// Builds the header of a manifest whose keys these tests keep.
    /// </summary>
    /// <returns>The preamble.</returns>
    private static ManifestPreamble Preamble()
    {
        return new ManifestPreamble(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
            Salt(1),
            new byte[32],
            [1]
        );
    }

    /// <summary>
    /// Builds a salt whose bytes are all the given value.
    /// </summary>
    /// <param name="value">The value of every byte.</param>
    /// <returns>The salt.</returns>
    private static byte[] Salt(byte value)
    {
        var salt = new byte[EncryptionConstants.SaltSize];
        Array.Fill(salt, value);
        return salt;
    }

    /// <summary>
    /// Expands a key schedule whose sub-keys are recorded.
    /// </summary>
    /// <returns>The keys.</returns>
    private static ArchiveKeys Keys()
    {
        return RecordedKeys().Keys;
    }

    /// <summary>
    /// Expands a key schedule and returns the sub-keys it holds alongside it, so a test can check
    /// whether they were wiped.
    /// </summary>
    /// <returns>The recorded sub-keys and the key schedule.</returns>
    private static (List<RecordingEncryptionKey> SubKeys, ArchiveKeys Keys) RecordedKeys()
    {
        RecordingKeyExpansionStrategy expansion = new();
        var keys = ArchiveKeys.FromMasterKey(
            new byte[EncryptionConstants.KeySize / 8],
            expansion,
            new RecordingChunkHashStrategy()
        );
        return ([.. expansion.Expansions.Select(static expanded => expanded.Key)], keys);
    }
}
