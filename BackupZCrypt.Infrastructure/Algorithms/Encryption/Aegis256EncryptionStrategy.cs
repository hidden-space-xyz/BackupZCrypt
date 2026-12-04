using BackupZCrypt.Domain.Algorithms;

using AeadAlgorithm = NSec.Cryptography.AeadAlgorithm;

namespace BackupZCrypt.Infrastructure.Algorithms.Encryption;

/// <summary>
/// AEAD encryption strategy using AEGIS-256 (libsodium, through NSec): a 256-bit key, a 256-bit
/// nonce, and a 256-bit authentication tag appended to the ciphertext.
/// </summary>
internal sealed class Aegis256EncryptionStrategy : NSecAeadEncryptionStrategyBase
{
    /// <summary>
    /// Gets the algorithm identifier (<see cref="EncryptionAlgorithm.Aegis256"/>) used to select this strategy.
    /// </summary>
    public override EncryptionAlgorithm Id => EncryptionAlgorithm.Aegis256;

    /// <inheritdoc/>
    protected override AeadAlgorithm Algorithm => AeadAlgorithm.Aegis256;
}
