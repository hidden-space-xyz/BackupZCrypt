using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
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
            Convert.ToBase64String(Preamble.MasterSalt),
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

        _ = await Assert.ThrowsAsync<CryptographicException>(this.OpenAsync);

        this.AssertKeysWiped();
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
    /// <returns>The opened backup, or the error explaining why it could not be opened.</returns>
    private Task<(OpenedBackup? Backup, LocalizableMessage? Error)> OpenAsync()
    {
        BackupOpener opener = new(
            this.manifestService,
            new ArchiveCipherFactory(
                Substitute.For<IStrategyRegistry<CompressionMode, ICompressionStrategy>>(),
                this.CreateEncryptions(),
                CreateKeyDerivations()
            )
        );

        return opener.OpenAsync(
            BackupRoot,
            Password,
            MessageCode.ManifestRequiredForDecryption,
            WrongPasswordCode,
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
