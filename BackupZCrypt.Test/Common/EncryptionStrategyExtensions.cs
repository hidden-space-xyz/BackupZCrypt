using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// Test conveniences over <see cref="IEncryptionAlgorithmStrategy"/>, whose production callers
/// encrypt straight into the buffer they store.
/// </summary>
internal static class EncryptionStrategyExtensions
{
    /// <summary>
    /// Encrypts into a new buffer of exactly the length the cipher produces: the ciphertext followed
    /// by the authentication tag.
    /// </summary>
    /// <param name="cipher">The cipher to encrypt with.</param>
    /// <param name="plaintext">The data to encrypt.</param>
    /// <param name="key">The symmetric encryption key, created by the cipher.</param>
    /// <param name="nonce">The nonce of the encryption.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext.</param>
    /// <returns>The ciphertext with its appended authentication tag.</returns>
    public static byte[] EncryptToArray(
        this IEncryptionAlgorithmStrategy cipher,
        ReadOnlySpan<byte> plaintext,
        IEncryptionKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData
    )
    {
        var ciphertext = new byte[plaintext.Length + EncryptionConstants.GetTagSize(cipher.Id)];
        cipher.EncryptChunk(plaintext, key, nonce, associatedData, ciphertext);
        return ciphertext;
    }
}
