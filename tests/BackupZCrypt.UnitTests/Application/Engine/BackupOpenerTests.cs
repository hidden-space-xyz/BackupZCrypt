using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Hosting;
using BackupZCrypt.UnitTests.Application.Support;
using BackupZCrypt.UnitTests.Domain.Support;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="BackupOpener"/>, which must wipe every key it derives on every path that opens nothing.
/// </summary>
public sealed class BackupOpenerTests
{
    private const string Password = "open sesame";

    private static readonly string Root = TestPaths.Combine("backup");

    private static readonly ManifestPreamble Preamble = new(
        EncryptionAlgorithm.Aegis256,
        KeyDerivationAlgorithm.Argon2id,
        KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
        new byte[EncryptionConstants.SaltSize],
        [1],
        [2]
    );

    private static readonly ChunkManifestData Manifest = new(
        new ManifestHeader(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
            CompressionMode.Automatic
        ),
        new byte[EncryptionConstants.SaltSize],
        []
    );

    private readonly IManifestService manifests = Substitute.For<IManifestService>();

    private readonly TrackedKeys.EncryptionStrategy encryption = new(EncryptionAlgorithm.Aegis256);

    private readonly TrackedKeys.ChunkHashStrategy chunkHash = new();

    private readonly FastKeyDerivationStrategy keyDerivation = new(KeyDerivationAlgorithm.Argon2id);

    private readonly BackupOpener opener;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupOpenerTests"/> class with a manifest that opens.
    /// </summary>
    public BackupOpenerTests()
    {
        _ = this.manifests.ReadChunkManifestPreambleAsync(Root, Arg.Any<CancellationToken>()).Returns(Preamble);
        _ = this.manifests.DecryptChunkManifest(Arg.Any<ManifestPreamble>(), Arg.Any<IEncryptionKey>()).Returns(Manifest);

        this.opener = new BackupOpener(
            this.manifests,
            new ArchiveCipherFactory(
                TestCrypto.Compression,
                this.chunkHash,
                new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>([this.encryption]),
                new StrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>([this.keyDerivation])
            )
        );
    }

    private bool KeysWiped =>
        this.encryption.Expanded.All(static key => key.IsDisposed) && this.chunkHash.Expanded.All(static key => key.IsDisposed);

    private bool KeysIntact =>
        this.encryption.Expanded.All(static key => !key.IsDisposed) && this.chunkHash.Expanded.All(static key => !key.IsDisposed);

    [Theory]
    [InlineData(ManifestKind.Missing, MessageCode.ManifestRequiredForUpdate)]
    [InlineData(ManifestKind.PathNotFound, MessageCode.ManifestRequiredForUpdate)]
    [InlineData(ManifestKind.NotADirectory, MessageCode.ManifestRequiredForUpdate)]
    [InlineData(ManifestKind.Unsupported, MessageCode.ManifestUnsupported)]
    [InlineData(ManifestKind.Damaged, MessageCode.ManifestDamaged)]
    [InlineData(ManifestKind.Encrypted, MessageCode.ManifestDamaged)]
    [InlineData((ManifestKind)42, MessageCode.ManifestDamaged)]
    internal async Task AFolderWithoutAReadableManifestIsExplainedWithoutDerivingKeys(ManifestKind kind, MessageCode expected)
    {
        _ = this.manifests.ReadChunkManifestPreambleAsync(Root, Arg.Any<CancellationToken>()).Returns((ManifestPreamble?)null);
        _ = this.manifests.InspectManifestAsync(Root, Arg.Any<CancellationToken>()).Returns(kind);

        var (backup, error) = await this.OpenAsync(null);

        Assert.Null(backup);
        MessageAssert.Equal(MessageAssert.Message(expected), error!);
        Assert.Equal(0, this.keyDerivation.DerivationCount);
    }

    [Fact]
    internal async Task AManifestThatCannotBeReadIsReportedWithItsReasonInsteadOfAsDamaged()
    {
        _ = this.manifests.ReadChunkManifestPreambleAsync(Root, Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("in use", unchecked((int)0x80070020)));

        (OpenedBackup? backup, LocalizableMessage? error) = await this.OpenAsync(null);

        Assert.Null(backup);
        MessageAssert.Equal(
            MessageAssert.Message(MessageCode.ManifestUnreadableFormat, MessageAssert.Message(MessageCode.ReasonFileInUse)),
            error!
        );
        Assert.Equal(0, this.keyDerivation.DerivationCount);
    }

    [Fact]
    internal async Task AManifestThatCanNoLongerBeInspectedIsReportedAsInUse()
    {
        _ = this.manifests.ReadChunkManifestPreambleAsync(Root, Arg.Any<CancellationToken>()).Returns((ManifestPreamble?)null);
        _ = this.manifests.InspectManifestAsync(Root, Arg.Any<CancellationToken>()).Returns(ManifestKind.Unreadable);

        (_, LocalizableMessage? error) = await this.OpenAsync(null);

        MessageAssert.Equal(
            MessageAssert.Message(MessageCode.ManifestUnreadableFormat, MessageAssert.Message(MessageCode.ReasonFileInUse)),
            error!
        );
    }

    [Fact]
    internal async Task AWrongPasswordIsReportedAndTheKeysItDerivedAreWiped()
    {
        _ = this.manifests.DecryptChunkManifest(Arg.Any<ManifestPreamble>(), Arg.Any<IEncryptionKey>()).Returns((ChunkManifestData?)null);

        var (backup, error) = await this.OpenAsync(null);

        Assert.Null(backup);
        MessageAssert.Equal(MessageAssert.Message(MessageCode.VerifyInvalidPassword), error!);
        Assert.Equal(1, this.keyDerivation.DerivationCount);
        Assert.True(this.KeysWiped);
    }

    [Fact]
    internal async Task AManifestThatFailsToDecryptWipesTheKeysBeforeTheFailurePropagates()
    {
        _ = this.manifests.DecryptChunkManifest(Arg.Any<ManifestPreamble>(), Arg.Any<IEncryptionKey>())
            .Throws(new InvalidDataException("corrupt payload"));

        _ = await Assert.ThrowsAsync<InvalidDataException>(() => this.OpenAsync(null));

        Assert.True(this.KeysWiped);
    }

    [Fact]
    internal async Task TheManifestIsDecryptedWithTheManifestKey()
    {
        var (backup, _) = await this.OpenAsync(null);
        using (backup)
        {
            this.manifests.Received(1).DecryptChunkManifest(Preamble, this.encryption.Expanded[1]);
        }
    }

    [Fact]
    internal async Task WithoutAScopeTheOpenedBackupOwnsAndWipesItsKeys()
    {
        var (backup, error) = await this.OpenAsync(null);

        Assert.Null(error);
        Assert.NotNull(backup);
        Assert.True(backup.OwnsKeys);
        Assert.Same(Preamble, backup.Preamble);
        Assert.Same(Manifest, backup.Manifest);
        Assert.True(this.KeysIntact);

        backup.Dispose();

        Assert.True(this.KeysWiped);
    }

    [Fact]
    internal async Task WithAScopeKeysAreDerivedOnceAndWipedOnlyWhenTheScopeEnds()
    {
        var scope = new OperationScope();

        var (first, _) = await this.OpenAsync(scope);
        first!.Dispose();
        var (second, _) = await this.OpenAsync(scope);
        second!.Dispose();

        Assert.Equal(1, this.keyDerivation.DerivationCount);
        Assert.False(first.OwnsKeys);
        Assert.Same(first.Keys, second.Keys);
        Assert.True(this.KeysIntact);

        scope.Dispose();

        Assert.True(this.KeysWiped);
    }

    [Fact]
    internal async Task KeysTheScopeOwnsAreNotWipedWhenTheyDoNotOpenTheManifest()
    {
        using var scope = new OperationScope();
        var (first, _) = await this.OpenAsync(scope);
        first!.Dispose();
        _ = this.manifests.DecryptChunkManifest(Arg.Any<ManifestPreamble>(), Arg.Any<IEncryptionKey>()).Returns((ChunkManifestData?)null);

        var (second, error) = await this.OpenAsync(scope);

        Assert.Null(second);
        Assert.Equal(MessageCode.VerifyInvalidPassword, error!.Code);
        Assert.True(this.KeysIntact);

        _ = this.manifests.DecryptChunkManifest(Arg.Any<ManifestPreamble>(), Arg.Any<IEncryptionKey>()).Throws(new InvalidDataException());

        _ = await Assert.ThrowsAsync<InvalidDataException>(() => this.OpenAsync(scope));
        Assert.True(this.KeysIntact);
    }

    [Fact]
    internal async Task CancellationAfterReadingTheHeaderStopsBeforeAnyKeyIsDerived()
    {
        using var cancellation = new CancellationTokenSource();
        _ = this.manifests.ReadChunkManifestPreambleAsync(Root, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            cancellation.Cancel();
            return Preamble;
        });

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => this.opener.OpenAsync(
                Root,
                Password,
                MessageCode.ManifestRequiredForUpdate,
                MessageCode.VerifyInvalidPassword,
                null,
                cancellation.Token
            )
        );

        Assert.Equal(0, this.keyDerivation.DerivationCount);
    }

    private Task<(OpenedBackup? Backup, LocalizableMessage? Error)> OpenAsync(OperationScope? scope)
    {
        return this.opener.OpenAsync(
            Root,
            Password,
            MessageCode.ManifestRequiredForUpdate,
            MessageCode.VerifyInvalidPassword,
            scope,
            TestContext.Current.CancellationToken
        );
    }
}
