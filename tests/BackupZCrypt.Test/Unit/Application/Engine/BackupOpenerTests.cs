using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;
using BackupZCrypt.Test.Common;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="BackupOpener"/>, which derives an archive's keys and must wipe them on
/// every path that does not hand them over to the opened backup.
/// </summary>
public sealed class BackupOpenerTests
{
    /// <summary>
    /// The backup folder the opener is pointed at; only the substituted manifest service reads it.
    /// </summary>
    private const string BackupRoot = "backup";

    /// <summary>
    /// The password the keys are derived from.
    /// </summary>
    private const string Password = "Correct-Horse-Battery-Staple-42";

    /// <summary>
    /// The message the opener is told to report when the password does not open the manifest.
    /// </summary>
    private const MessageCode WrongPasswordCode = MessageCode.InvalidPassword;

    /// <summary>
    /// The preamble the substituted manifest service reads from the folder.
    /// </summary>
    private static readonly ManifestPreamble Preamble = new(
        EncryptionAlgorithm.Aegis256,
        KeyDerivationAlgorithm.Argon2id,
        KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
        new byte[EncryptionConstants.SaltSize],
        new byte[EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256)],
        []
    );

    /// <summary>
    /// The manifest service whose decryption each case scripts.
    /// </summary>
    private readonly IManifestService manifestService = Substitute.For<IManifestService>();

    /// <summary>
    /// The cipher that expands the archive's sub-keys, recording each key it hands out.
    /// </summary>
    private readonly RecordingKeyExpansionStrategy encryption = new();

    /// <summary>
    /// The manifest key the opener handed to the manifest service, captured to check what became of it.
    /// </summary>
    private IEncryptionKey? manifestKey;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupOpenerTests"/> class with a folder whose
    /// preamble reads successfully.
    /// </summary>
    public BackupOpenerTests()
    {
        _ = this.manifestService
            .ReadChunkManifestPreambleAsync(BackupRoot, Arg.Any<CancellationToken>())
            .Returns(Preamble);
    }

    [Fact]
    internal async Task Open_ManifestDecrypts_HandsTheKeyScheduleOverToTheOpenedBackup()
    {
        ChunkManifestData manifest = new(
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.None
            ),
            Preamble.MasterSalt,
            []
        );
        _ = this.manifestService
            .DecryptChunkManifest(Preamble, Arg.Any<IEncryptionKey>())
            .Returns(call =>
            {
                this.manifestKey = call.ArgAt<IEncryptionKey>(1);
                return manifest;
            });

        var (backup, error) = await this.OpenAsync();

        using (backup)
        {
            Assert.Multiple(
                () => Assert.Null(error),
                () => Assert.Same(manifest, backup?.Manifest),
                () => Assert.Same(this.manifestKey, backup?.Keys.ManifestEncryptionKey),
                () => Assert.All(this.encryption.Expansions, static e => Assert.False(e.Key.IsDisposed))
            );
        }

        this.AssertKeysWiped();
    }

    [Fact]
    internal async Task Open_WrongPassword_ReportsTheGivenCodeAndWipesTheKeys()
    {
        _ = this.manifestService
            .DecryptChunkManifest(Preamble, Arg.Any<IEncryptionKey>())
            .Returns(call =>
            {
                this.manifestKey = call.ArgAt<IEncryptionKey>(1);
                return null;
            });

        var (backup, error) = await this.OpenAsync();

        Assert.Multiple(
            () => Assert.Null(backup),
            () => Assert.Equal(WrongPasswordCode, error?.Code),
            this.AssertKeysWiped
        );
    }

    [Fact]
    internal async Task Open_ManifestDecryptionThrows_PropagatesAndWipesTheKeys()
    {
        _ = this.manifestService
            .DecryptChunkManifest(Preamble, Arg.Any<IEncryptionKey>())
            .Returns(call =>
            {
                this.manifestKey = call.ArgAt<IEncryptionKey>(1);
                throw new CryptographicException("injected failure");
            });

        _ = await Assert.ThrowsAsync<CryptographicException>(() => this.OpenAsync());

        this.AssertKeysWiped();
    }

    [Fact]
    internal async Task Open_TwiceWithinOneScope_DerivesTheKeysOnceAndLeavesThemToTheScope()
    {
        var manifest = this.ScriptDecryptableManifest();
        OperationScope scope = new();

        var (first, _) = await this.OpenAsync(scope);
        var (second, _) = await this.OpenAsync(scope);
        first!.Dispose();
        second!.Dispose();
        var wipedBeforeTheScopeEnds = this.encryption.Expansions.Any(static e => e.Key.IsDisposed);
        scope.Dispose();

        Assert.Multiple(
            () => Assert.Same(manifest, second.Manifest),
            () => Assert.Same(first.Keys, second.Keys),
            () => Assert.False(first.OwnsKeys),
            () => Assert.False(second.OwnsKeys),
            () => Assert.Equal(2, this.encryption.Expansions.Count),
            () => Assert.False(wipedBeforeTheScopeEnds, "A key the scope keeps was wiped by a backup that does not own it."),
            () => Assert.All(this.encryption.Expansions, static e => Assert.True(e.Key.IsDisposed))
        );
    }

    [Fact]
    internal async Task Open_WrongPasswordWithinAScope_WipesTheKeysAndKeepsNone()
    {
        _ = this.manifestService
            .DecryptChunkManifest(Preamble, Arg.Any<IEncryptionKey>())
            .Returns(call =>
            {
                this.manifestKey = call.ArgAt<IEncryptionKey>(1);
                return null;
            });
        using OperationScope scope = new();

        var (backup, error) = await this.OpenAsync(scope);

        Assert.Multiple(
            () => Assert.Null(backup),
            () => Assert.Equal(WrongPasswordCode, error?.Code),
            () => Assert.Null(scope.FindKeys(Preamble, Password)),
            this.AssertKeysWiped
        );
    }

    [Fact]
    internal async Task Open_DecryptionThrowsWithKeysTheScopeKeeps_LeavesTheKeysToTheScope()
    {
        _ = this.ScriptDecryptableManifest();
        using OperationScope scope = new();
        var (opened, _) = await this.OpenAsync(scope);
        opened!.Dispose();
        _ = this.manifestService
            .DecryptChunkManifest(Preamble, Arg.Any<IEncryptionKey>())
            .Returns(_ => throw new CryptographicException("injected failure"));

        _ = await Assert.ThrowsAsync<CryptographicException>(() => this.OpenAsync(scope));

        Assert.Multiple(
            () => Assert.All(this.encryption.Expansions, static e => Assert.False(e.Key.IsDisposed)),
            () => Assert.Same(opened.Keys, scope.FindKeys(Preamble, Password))
        );
    }

    /// <summary>
    /// Scripts the manifest service to decrypt a manifest under any key.
    /// </summary>
    /// <returns>The manifest it decrypts.</returns>
    private ChunkManifestData ScriptDecryptableManifest()
    {
        ChunkManifestData manifest = new(
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.None
            ),
            Preamble.MasterSalt,
            []
        );
        _ = this.manifestService.DecryptChunkManifest(Preamble, Arg.Any<IEncryptionKey>()).Returns(manifest);
        return manifest;
    }

    /// <summary>
    /// Creates a key derivation registry whose only strategy derives a master key from the password.
    /// </summary>
    /// <returns>The substitute registry.</returns>
    private static IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy> CreateKeyDerivations()
    {
        var registry = Substitute.For<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>();
        _ = registry.Resolve(KeyDerivationAlgorithm.Argon2id).Returns(new RecordingKeyDerivationStrategy());
        return registry;
    }

    /// <summary>
    /// Creates an encryption registry whose only strategy is the recording cipher.
    /// </summary>
    /// <returns>The substitute registry.</returns>
    private IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> CreateEncryptions()
    {
        var registry = Substitute.For<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();
        _ = registry.Resolve(EncryptionAlgorithm.Aegis256).Returns(this.encryption);
        return registry;
    }

    /// <summary>
    /// Opens the backup folder with the scripted manifest service.
    /// </summary>
    /// <param name="scope">The scope of the operation, or <see langword="null"/>.</param>
    /// <returns>The opened backup, or the error explaining why it could not be opened.</returns>
    private Task<(OpenedBackup? Backup, LocalizableMessage? Error)> OpenAsync(OperationScope? scope = null)
    {
        BackupOpener opener = new(
            this.manifestService,
            new ArchiveCipherFactory(
                Substitute.For<ICompressionStrategy>(),
                new Blake2bChunkHashStrategy(),
                this.CreateEncryptions(),
                CreateKeyDerivations()
            )
        );

        return opener.OpenAsync(
            BackupRoot,
            Password,
            MessageCode.ManifestRequiredForDecryption,
            WrongPasswordCode,
            scope,
            CancellationToken.None
        );
    }

    /// <summary>
    /// Asserts that the opener handed the manifest sub-key to the manifest service and that every
    /// sub-key it derived has been wiped since.
    /// </summary>
    private void AssertKeysWiped()
    {
        Assert.Multiple(
            () => Assert.Equal(2, this.encryption.Expansions.Count),
            () => Assert.Same(this.encryption.Expansions[1].Key, this.manifestKey),
            () => Assert.All(this.encryption.Expansions, static e => Assert.True(e.Key.IsDisposed))
        );
    }
}
