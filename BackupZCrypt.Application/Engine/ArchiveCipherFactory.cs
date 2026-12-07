using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Resolves the algorithms an archive names into what its operations encrypt and decrypt with: the
/// key schedule derived from the password, and the chunk sealer built from it.
/// </summary>
/// <param name="compressionStrategies">The registered compression strategies, looked up by mode.</param>
/// <param name="encryptionStrategies">The registered encryption strategies, looked up by algorithm.</param>
/// <param name="keyDerivationStrategies">The registered key derivation strategies, looked up by algorithm.</param>
internal sealed class ArchiveCipherFactory(
    IStrategyRegistry<CompressionMode, ICompressionStrategy> compressionStrategies,
    IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> encryptionStrategies,
    IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy> keyDerivationStrategies
)
{
    /// <summary>
    /// Derives an archive's key schedule from its password, master salt, and key derivation cost
    /// parameters, with sub-keys created by the archive's cipher.
    /// </summary>
    /// <param name="password">The password as the user typed it.</param>
    /// <param name="masterSalt">The archive's master salt.</param>
    /// <param name="keyDerivation">The key derivation function the archive names.</param>
    /// <param name="keyDerivationParameters">The cost parameters the archive records for its key derivation function.</param>
    /// <param name="encryption">The cipher the archive names.</param>
    /// <returns>The key schedule, owned and disposed of by the caller.</returns>
    internal ArchiveKeys DeriveKeys(
        string password,
        byte[] masterSalt,
        KeyDerivationAlgorithm keyDerivation,
        KeyDerivationParameters keyDerivationParameters,
        EncryptionAlgorithm encryption
    )
    {
        return ArchiveKeys.Derive(
            password,
            masterSalt,
            keyDerivationStrategies.Resolve(keyDerivation),
            keyDerivationParameters,
            encryptionStrategies.Resolve(encryption)
        );
    }

    /// <summary>
    /// Builds the chunk sealer of an archive from its key schedule.
    /// </summary>
    /// <param name="keys">The archive's keys, which stay owned by the caller.</param>
    /// <param name="algorithm">The cipher the archive's chunks are encrypted with.</param>
    /// <param name="compression">The compression applied to the archive's chunks before encryption.</param>
    /// <returns>The set sharing the caller's chunk encryption key.</returns>
    internal ChunkCipherSet CreateChunkCipher(
        ArchiveKeys keys,
        EncryptionAlgorithm algorithm,
        CompressionMode compression
    )
    {
        return ChunkCipherSet.For(
            keys,
            encryptionStrategies.Resolve(algorithm),
            compressionStrategies.ResolveOrNull(compression)
        );
    }
}
