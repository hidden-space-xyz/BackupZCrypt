using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="OperationScope"/>, which shares the walk of the source and the derived keys
/// between the steps of one operation and wipes the keys when the operation ends.
/// </summary>
public sealed class OperationScopeTests
{
    private const string Password = "correct horse battery staple";

    private static readonly string Source = TestPaths.Combine("source");

    private static readonly ManifestPreamble Preamble = new(
        EncryptionAlgorithm.Aegis256,
        KeyDerivationAlgorithm.Argon2id,
        KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
        [1, 2, 3, 4],
        [9],
        [8]
    );

    [Fact]
    internal async Task AWalkKeptForAPathIsReturnedWithoutWalkingAgain()
    {
        using var scope = new OperationScope();
        var snapshot = EmptySnapshot();
        var scan = Substitute.For<IDirectoryScanService>();
        scope.KeepSourceSnapshot(Source, snapshot);

        var returned = await scope.ScanSourceAsync(scan, Source, TestContext.Current.CancellationToken);

        Assert.Same(snapshot, returned);
        Assert.Empty(scan.ReceivedCalls());
    }

    [Fact]
    internal async Task AnotherPathIsWalkedAndTheNewWalkIsKept()
    {
        using var scope = new OperationScope();
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Source, "a.txt"), [1]);
        scope.KeepSourceSnapshot(TestPaths.Combine("other"), EmptySnapshot());

        var first = await scope.ScanSourceAsync(fileSystem, Source, TestContext.Current.CancellationToken);
        var second = await scope.ScanSourceAsync(fileSystem, Source, TestContext.Current.CancellationToken);

        Assert.NotNull(first);
        Assert.Equal(["a.txt"], first.Files.Select(static file => file.RelativePath));
        Assert.Same(first, second);
        Assert.Equal(1, fileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task PathsDifferingOnlyInCaseAreDifferentWalks()
    {
        using var scope = new OperationScope();
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Source.ToUpperInvariant());
        scope.KeepSourceSnapshot(Source, EmptySnapshot());

        _ = await scope.ScanSourceAsync(fileSystem, Source.ToUpperInvariant(), TestContext.Current.CancellationToken);

        Assert.Equal(1, fileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task AMissingSourceIsNotKept()
    {
        using var scope = new OperationScope();
        var fileSystem = new InMemoryFileSystem();

        Assert.Null(await scope.ScanSourceAsync(fileSystem, Source, TestContext.Current.CancellationToken));

        _ = fileSystem.AddDirectory(Source);

        Assert.NotNull(await scope.ScanSourceAsync(fileSystem, Source, TestContext.Current.CancellationToken));
        Assert.Equal(2, fileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal void NoKeysAreFoundBeforeAnyAreKept()
    {
        using var scope = new OperationScope();

        Assert.Null(scope.FindKeys(Preamble, Password));
    }

    [Fact]
    internal void KeysAreFoundForTheSameHeaderAndPassword()
    {
        using var scope = new OperationScope();
        var keys = TrackedKeys.Create();
        scope.KeepKeys(Preamble, Password, keys);

        var sameHeader = Preamble with { MasterSalt = [1, 2, 3, 4], Nonce = [7], EncryptedPayload = [6] };

        Assert.Same(keys, scope.FindKeys(sameHeader, Password));
        Assert.True(TrackedKeys.IsUntouched(keys));
    }

    /// <summary>
    /// Gets the ways a manifest can differ from the one the keys were derived for.
    /// </summary>
    public static TheoryData<string> Differences => ["password", "case", "salt", "algorithm", "kdf", "memory", "iterations"];

    [Theory]
    [MemberData(nameof(Differences))]
    internal void KeysAreNotReusedForAnythingThatWouldDeriveOthers(string difference)
    {
        using var scope = new OperationScope();
        scope.KeepKeys(Preamble, Password, TrackedKeys.Create());
        var parameters = Preamble.KeyDerivationParameters;

        var (preamble, password) = difference switch
        {
            "password" => (Preamble, Password + "!"),
            "case" => (Preamble, Password.ToUpperInvariant()),
            "salt" => (Preamble with { MasterSalt = [1, 2, 3, 5] }, Password),
            "algorithm" => (Preamble with { Algorithm = EncryptionAlgorithm.XChaCha20Poly1305 }, Password),
            "kdf" => (Preamble with { KeyDerivation = KeyDerivationAlgorithm.Scrypt }, Password),
            "memory" => (Preamble with { KeyDerivationParameters = parameters with { MemorySize = parameters.MemorySize * 2 } }, Password),
            _ => (Preamble with { KeyDerivationParameters = parameters with { Iterations = parameters.Iterations + 1 } }, Password),
        };

        Assert.Null(scope.FindKeys(preamble, password));
    }

    [Fact]
    internal void KeepingNewKeysWipesTheOldOnes()
    {
        using var scope = new OperationScope();
        var first = TrackedKeys.Create();
        var second = TrackedKeys.Create();
        scope.KeepKeys(Preamble, Password, first);

        scope.KeepKeys(Preamble, Password + "2", second);

        Assert.True(TrackedKeys.IsWiped(first));
        Assert.True(TrackedKeys.IsUntouched(second));
        Assert.Same(second, scope.FindKeys(Preamble, Password + "2"));
        Assert.Null(scope.FindKeys(Preamble, Password));
    }

    [Fact]
    internal void KeepingTheSameKeysAgainDoesNotWipeThem()
    {
        using var scope = new OperationScope();
        var keys = TrackedKeys.Create();
        scope.KeepKeys(Preamble, Password, keys);

        scope.KeepKeys(Preamble, Password, keys);

        Assert.True(TrackedKeys.IsUntouched(keys));
    }

    [Fact]
    internal async Task DisposingWipesTheKeysAndForgetsTheWalk()
    {
        var scope = new OperationScope();
        var keys = TrackedKeys.Create();
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Source);
        scope.KeepKeys(Preamble, Password, keys);
        scope.KeepSourceSnapshot(Source, EmptySnapshot());

        scope.Dispose();

        Assert.True(TrackedKeys.IsWiped(keys));
        Assert.Null(scope.FindKeys(Preamble, Password));
        _ = await scope.ScanSourceAsync(fileSystem, Source, TestContext.Current.CancellationToken);
        Assert.Equal(1, fileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal void KeysHandedToADisposedScopeAreWipedAtOnce()
    {
        var scope = new OperationScope();
        scope.Dispose();
        var keys = TrackedKeys.Create();

        scope.KeepKeys(Preamble, Password, keys);

        Assert.True(TrackedKeys.IsWiped(keys));
        Assert.Null(scope.FindKeys(Preamble, Password));
    }

    [Fact]
    internal void MissingArgumentsAreRejected()
    {
        using var scope = new OperationScope();
        var keys = TrackedKeys.Create();

        _ = Assert.Throws<ArgumentNullException>(() => scope.KeepSourceSnapshot(null!, EmptySnapshot()));
        _ = Assert.Throws<ArgumentNullException>(() => scope.KeepSourceSnapshot(Source, null!));
        _ = Assert.Throws<ArgumentNullException>(() => scope.FindKeys(null!, Password));
        _ = Assert.Throws<ArgumentNullException>(() => scope.KeepKeys(null!, Password, keys));
        _ = Assert.Throws<ArgumentNullException>(() => scope.KeepKeys(Preamble, null!, keys));
        _ = Assert.Throws<ArgumentNullException>(() => scope.KeepKeys(Preamble, Password, null!));
        Assert.True(TrackedKeys.IsUntouched(keys));
    }

    private static SourceSnapshot EmptySnapshot()
    {
        return new SourceSnapshot([], [], [], [], [], [], [], [], []);
    }
}
