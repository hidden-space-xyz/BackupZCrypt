using BackupZCrypt.Domain.Algorithms;

using AeadAlgorithm = NSec.Cryptography.AeadAlgorithm;

namespace BackupZCrypt.Infrastructure.Algorithms.Encryption;

/// <summary>
/// AEAD encryption strategy using XChaCha20-Poly1305 (libsodium, through NSec): a 256-bit key, a
/// 192-bit nonce, and a 128-bit Poly1305 authentication tag appended to the ciphertext.
/// </summary>
internal sealed class XChaCha20Poly1305EncryptionStrategy : NSecAeadEncryptionStrategyBase
{
    /// <summary>
    /// Gets the algorithm identifier (<see cref="EncryptionAlgorithm.XChaCha20Poly1305"/>) used to select this strategy.
    /// </summary>
    public override EncryptionAlgorithm Id => EncryptionAlgorithm.XChaCha20Poly1305;

    /// <inheritdoc/>
    protected override AeadAlgorithm Algorithm => AeadAlgorithm.XChaCha20Poly1305;
}
