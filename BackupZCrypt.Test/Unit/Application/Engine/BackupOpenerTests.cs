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
/// Unit tests for <see cref="BackupOpener"/>, which tries the manifest and then its mirror, tells a
/// wrong password apart from a damaged manifest by the key check value, and must wipe every key
/// schedule it derives on every path that does not hand one over to the opened backup.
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
    /// The manifest service whose preambles and decryption each case scripts.
    /// </summary>
    private readonly IManifestService manifestService = Substitute.For<IManifestService>();

    /// <summary>
    /// The cipher that expands the archive's sub-keys, recording each key it hands out.
    /// </summary>
    private readonly RecordingKeyExpansionStrategy encryption = new();

    /// <summary>
    /// The decrypted manifest every case that opens the backup hands back.
    /// </summary>
    private readonly ChunkManifestData manifest = new(
        new ManifestHeader(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
        Convert.ToBase64String(new byte[EncryptionConstants.SaltSize]),
        []
    );

    [Fact]
    internal async Task Open_ManifestDecrypts_HandsTheKeyScheduleOverToTheOpenedBackup()
    {
        var preamble = Preamble();
        this.ReadsPreambles(preamble);
        this.Decrypts(preamble, this.manifest);

        var (backup, error) = await this.OpenAsync(TestContext.Current.CancellationToken);

        using (backup)
        {
            Assert.Multiple(
                () => Assert.Null(error),
                () => Assert.Same(preamble, backup?.Preamble),
                () => Assert.Same(this.manifest, backup?.Manifest),
                () => Assert.Same(this.encryption.Expansions[1].Key, backup?.Keys.ManifestEncryptionKey),
                () => Assert.All(this.encryption.Expansions, static e => Assert.False(e.Key.IsDisposed))
            );
        }

        this.AssertKeysWiped(derivations: 1);
    }

    [Fact]
    internal async Task Open_KeyCheckMatchesNeitherFile_ReportsTheWrongPasswordWithoutDecrypting()
    {
        this.ReadsPreambles(Preamble(password: "another password"), Preamble(password: "another password"));

        var (backup, error) = await this.OpenAsync(TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Null(backup),
            () => Assert.Equal(WrongPasswordCode, error?.Code),
            () => _ = this.manifestService.DidNotReceive().DecryptChunkManifest(
                Arg.Any<ManifestPreamble>(),
                Arg.Any<IEncryptionKey>()
            ),
            () => this.AssertKeysWiped(derivations: 1)
        );
    }

    [Fact]
    internal async Task Open_KeyCheckMatchesButNeitherFileDecrypts_ReportsTheManifestDamaged()
    {
        var manifestPreamble = Preamble();
        var mirrorPreamble = Preamble();
        this.ReadsPreambles(manifestPreamble, mirrorPreamble);
        this.Decrypts(manifestPreamble, null);
        this.Decrypts(mirrorPreamble, null);

        var (backup, error) = await this.OpenAsync(TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Null(backup),
            () => Assert.Equal(MessageCode.ManifestDamaged, error?.Code),
            () => _ = this.manifestService.Received(1).DecryptChunkManifest(manifestPreamble, Arg.Any<IEncryptionKey>()),
            () => _ = this.manifestService.Received(1).DecryptChunkManifest(mirrorPreamble, Arg.Any<IEncryptionKey>()),
            () => this.AssertKeysWiped(derivations: 1)
        );
    }

    [Fact]
    internal async Task Open_ManifestDoesNotDecrypt_OpensTheMirrorWithTheSameKeys()
    {
        var manifestPreamble = Preamble();
        var mirrorPreamble = Preamble();
        this.ReadsPreambles(manifestPreamble, mirrorPreamble);
        this.Decrypts(manifestPreamble, null);
        this.Decrypts(mirrorPreamble, this.manifest);

        var (backup, error) = await this.OpenAsync(TestContext.Current.CancellationToken);

        using (backup)
        {
            Assert.Multiple(
                () => Assert.Null(error),
                () => Assert.Same(mirrorPreamble, backup?.Preamble),
                () => Assert.Same(this.manifest, backup?.Manifest),
                () => Assert.Equal(2, this.encryption.Expansions.Count),
                () => Assert.All(this.encryption.Expansions, static e => Assert.False(e.Key.IsDisposed))
            );
        }

        this.AssertKeysWiped(derivations: 1);
    }

    [Fact]
    internal async Task Open_ManifestHeaderDamaged_DerivesTheMirrorsOwnKeysAndWipesTheFirst()
    {
        var damagedPreamble = Preamble(saltSeed: 1, password: "another password");
        var mirrorPreamble = Preamble();
        this.ReadsPreambles(damagedPreamble, mirrorPreamble);
        this.Decrypts(mirrorPreamble, this.manifest);

        var (backup, error) = await this.OpenAsync(TestContext.Current.CancellationToken);

        using (backup)
        {
            Assert.Multiple(
                () => Assert.Null(error),
                () => Assert.Same(mirrorPreamble, backup?.Preamble),
                () => Assert.Equal(4, this.encryption.Expansions.Count),
                () => Assert.True(this.encryption.Expansions[0].Key.IsDisposed),
                () => Assert.True(this.encryption.Expansions[1].Key.IsDisposed),
                () => Assert.Same(this.encryption.Expansions[3].Key, backup?.Keys.ManifestEncryptionKey),
                () => Assert.False(this.encryption.Expansions[3].Key.IsDisposed)
            );
        }

        this.AssertKeysWiped(derivations: 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task Open_MirrorNamesAnotherCipherOrKeyDerivation_DerivesItsOwnKeys(bool changesCipher)
    {
        var manifestPreamble = Preamble();
        var mirrorPreamble = changesCipher
            ? Preamble() with { Algorithm = EncryptionAlgorithm.XChaCha20Poly1305 }
            : Preamble() with { KeyDerivation = (KeyDerivationAlgorithm)1 };
        this.ReadsPreambles(manifestPreamble, mirrorPreamble);
        this.Decrypts(manifestPreamble, null);
        this.Decrypts(mirrorPreamble, this.manifest);

        var (backup, error) = await this.OpenAsync(TestContext.Current.CancellationToken);

        using (backup)
        {
            Assert.Multiple(
                () => Assert.Null(error),
                () => Assert.Same(mirrorPreamble, backup?.Preamble),
                () => Assert.Equal(4, this.encryption.Expansions.Count),
                () => Assert.Same(this.encryption.Expansions[3].Key, backup?.Keys.ManifestEncryptionKey)
            );
        }

        this.AssertKeysWiped(derivations: 2);
    }

    [Fact]
    internal async Task Open_ManifestDecryptionThrows_PropagatesAndWipesTheKeys()
    {
        var preamble = Preamble();
        this.ReadsPreambles(preamble);
        _ = this.manifestService
            .DecryptChunkManifest(preamble, Arg.Any<IEncryptionKey>())
            .Returns(static _ => throw new CryptographicException("injected failure"));

        _ = await Assert.ThrowsAsync<CryptographicException>(() => this.OpenAsync(TestContext.Current.CancellationToken));

        this.AssertKeysWiped(derivations: 1);
    }

    [Fact]
    internal async Task Open_Cancelled_DerivesNoKeys()
    {
        this.ReadsPreambles(Preamble());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => this.OpenAsync(new CancellationToken(canceled: true))
        );

        Assert.Empty(this.encryption.Expansions);
    }

    /// <summary>
    /// Builds the preamble of a manifest written with a password, whose key check value is the one
    /// the recording key derivation yields for that password.
    /// </summary>
    /// <param name="saltSeed">The byte every position of the recorded master salt holds.</param>
    /// <param name="password">The password the manifest was written with.</param>
    /// <returns>The preamble.</returns>
    private static ManifestPreamble Preamble(byte saltSeed = 0, string password = Password)
    {
        var keyCheck = new byte[EncryptionConstants.KeyCheckSize];
        HKDF.Expand(
            HashAlgorithmName.SHA256,
            RecordingKeyDerivationStrategy.KeyFor(password, EncryptionConstants.KeySize / 8),
            keyCheck,
            "key-check"u8
        );

        return new ManifestPreamble(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            Enumerable.Repeat(saltSeed, EncryptionConstants.SaltSize).ToArray(),
            keyCheck,
            new byte[EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256)],
            [1]
        );
    }

    /// <summary>
    /// Creates a key derivation registry whose only strategy derives a master key from the password.
    /// </summary>
    /// <returns>The substitute registry.</returns>
    private static IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy> CreateKeyDerivations()
    {
        var registry = Substitute.For<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>();
        _ = registry.Resolve(Arg.Any<KeyDerivationAlgorithm>()).Returns(new RecordingKeyDerivationStrategy());
        return registry;
    }

    /// <summary>
    /// Scripts the preambles the manifest service reads from the folder.
    /// </summary>
    /// <param name="preambles">The preambles of the manifest and its mirror, as far as they are readable.</param>
    private void ReadsPreambles(params ManifestPreamble[] preambles)
    {
        _ = this.manifestService
            .ReadChunkManifestPreamblesAsync(BackupRoot, Arg.Any<CancellationToken>())
            .Returns(preambles);
    }

    /// <summary>
    /// Scripts what decrypting one preamble yields.
    /// </summary>
    /// <param name="preamble">The preamble.</param>
    /// <param name="decrypted">The manifest it decrypts to, or <see langword="null"/> when it does not decrypt.</param>
    private void Decrypts(ManifestPreamble preamble, ChunkManifestData? decrypted)
    {
        _ = this.manifestService
            .DecryptChunkManifest(preamble, Arg.Any<IEncryptionKey>())
            .Returns(decrypted);
    }

    /// <summary>
    /// Creates an encryption registry whose only strategy is the recording cipher.
    /// </summary>
    /// <returns>The substitute registry.</returns>
    private IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> CreateEncryptions()
    {
        var registry = Substitute.For<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();
        _ = registry.Resolve(Arg.Any<EncryptionAlgorithm>()).Returns(this.encryption);
        return registry;
    }

    /// <summary>
    /// Opens the backup folder with the scripted manifest service.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The opened backup, or the error explaining why it could not be opened.</returns>
    private Task<(OpenedBackup? Backup, LocalizableMessage? Error)> OpenAsync(
        CancellationToken cancellationToken
    )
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
            cancellationToken
        );
    }

    /// <summary>
    /// Asserts that the opener derived the given number of key schedules, each expanding the chunk
    /// and then the manifest sub-key, and that every sub-key it derived has been wiped since.
    /// </summary>
    /// <param name="derivations">The number of key schedules the opener derived.</param>
    private void AssertKeysWiped(int derivations)
    {
        Assert.Multiple(
            () => Assert.Equal(2 * derivations, this.encryption.Expansions.Count),
            () => Assert.All(this.encryption.Expansions, static e => Assert.True(e.Key.IsDisposed))
        );
    }
}
