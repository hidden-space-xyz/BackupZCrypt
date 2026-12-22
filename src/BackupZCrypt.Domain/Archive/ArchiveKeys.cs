using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The key schedule of an archive: the purpose-bound sub-keys expanded for chunk encryption, the
/// manifest, and chunk hashing from the master key derived from the password, the master salt, and
/// the key derivation cost parameters. Disposing the set wipes every key it holds.
/// </summary>
/// <remarks>
/// Every archive is keyed this way, so the sub-key labels, the HKDF-Expand over SHA-256 they are
/// expanded with, and the password normalization are part of the format and are pinned by the
/// committed format fixtures. The master key only lives on the stack while the sub-keys are
/// expanded from it, and the sub-keys are created by the archive's cipher and by the chunk hash
/// strategy, which keep their bytes out of reach of the rest of the application.
/// </remarks>
public sealed class ArchiveKeys : IDisposable
{
    /// <summary>
    /// The length in bytes of the master key.
    /// </summary>
    private const int KeySizeBytes = EncryptionConstants.KeySize / 8;

    /// <summary>
    /// The prefix every sub-key label opens with: the application and the version of the key
    /// schedule, so no other application or later key schedule that expands the same master key
    /// arrives at the same sub-key.
    /// </summary>
    private const string SubKeyLabelPrefix = "BackupZCrypt/v1/";

    /// <summary>
    /// The label of the chunk hash sub-key, after <see cref="SubKeyLabelPrefix"/>: the hash function
    /// and the purpose, the same whatever cipher the archive is encrypted with.
    /// </summary>
    private const string ChunkHashLabel = "blake2b-256/chunk-hash";

    /// <summary>
    /// Initializes a new instance of the <see cref="ArchiveKeys"/> class, taking ownership of every key.
    /// </summary>
    /// <param name="chunkEncryptionKey">The sub-key chunk contents are encrypted with.</param>
    /// <param name="manifestEncryptionKey">The sub-key the manifest is encrypted with.</param>
    /// <param name="chunkHashKey">The sub-key chunk hashes are computed under.</param>
    private ArchiveKeys(IEncryptionKey chunkEncryptionKey, IEncryptionKey manifestEncryptionKey, IChunkHashKey chunkHashKey)
    {
        this.ChunkEncryptionKey = chunkEncryptionKey;
        this.ManifestEncryptionKey = manifestEncryptionKey;
        this.ChunkHashKey = chunkHashKey;
    }

    /// <summary>
    /// Gets the sub-key used to encrypt and decrypt chunk contents.
    /// </summary>
    public IEncryptionKey ChunkEncryptionKey { get; }

    /// <summary>
    /// Gets the sub-key used to encrypt and decrypt the manifest.
    /// </summary>
    public IEncryptionKey ManifestEncryptionKey { get; }

    /// <summary>
    /// Gets the sub-key the hash that identifies each chunk is computed under.
    /// </summary>
    public IChunkHashKey ChunkHashKey { get; }

    /// <summary>
    /// Derives the key set of an archive from the password the user typed.
    /// </summary>
    /// <remarks>
    /// The password is normalized to Unicode normalization form C first, so the same characters open
    /// the archive whichever composed or decomposed form the keyboard, input method, or operating
    /// system produced. The master key is derived into a stack buffer that is zeroed before the
    /// method returns, whether it succeeds or throws.
    /// </remarks>
    /// <param name="password">The password as the user typed it.</param>
    /// <param name="masterSalt">The master salt generated for or read from the archive.</param>
    /// <param name="keyDerivation">The strategy implementing the archive's key derivation function.</param>
    /// <param name="parameters">The cost parameters the archive records for its key derivation function.</param>
    /// <param name="encryption">The strategy implementing the archive's cipher, which creates the encryption sub-keys.</param>
    /// <param name="chunkHash">The strategy that computes chunk hashes, which creates the chunk hash sub-key.</param>
    /// <returns>The derived key set, owned by the caller.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="KeyDerivationPolicy"/> does not accept <paramref name="parameters"/> for the
    /// function, or the cipher is not a defined one.
    /// </exception>
    /// <exception cref="CryptographicException">Key derivation fails.</exception>
    public static ArchiveKeys Derive(
        string password,
        byte[] masterSalt,
        IKeyDerivationAlgorithmStrategy keyDerivation,
        KeyDerivationParameters parameters,
        IEncryptionAlgorithmStrategy encryption,
        IChunkHashStrategy chunkHash
    )
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(masterSalt);
        ArgumentNullException.ThrowIfNull(keyDerivation);
        ArgumentNullException.ThrowIfNull(encryption);
        ArgumentNullException.ThrowIfNull(chunkHash);

        if (!KeyDerivationPolicy.IsAccepted(keyDerivation.Id, parameters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(parameters),
                parameters,
                "The key derivation cost parameters are outside the range this version accepts."
            );
        }

        Span<byte> masterKey = stackalloc byte[KeySizeBytes];

        try
        {
            keyDerivation.DeriveKey(NormalizePassword(password), masterSalt, parameters, masterKey);
            return FromMasterKey(masterKey, encryption, chunkHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    /// <summary>
    /// Expands the purpose-bound sub-keys from a master key with HKDF-Expand over SHA-256.
    /// </summary>
    /// <remarks>
    /// Only the expand step is applied because the master key is already a full-length output of a
    /// password-based KDF. The context label names the application, the version of the key schedule,
    /// the algorithm, and the purpose, as in <c>BackupZCrypt/v1/aegis-256/chunk-encryption</c> or
    /// <c>BackupZCrypt/v1/blake2b-256/chunk-hash</c>, which keeps each sub-key bound to one purpose of
    /// one algorithm and independent of the others. A sub-key already expanded is disposed of if a
    /// later one fails, so no key survives an error.
    /// </remarks>
    /// <param name="masterKey">The master key, which stays owned by the caller.</param>
    /// <param name="encryption">The strategy implementing the archive's cipher, which creates the encryption sub-keys.</param>
    /// <param name="chunkHash">The strategy that computes chunk hashes, which creates the chunk hash sub-key.</param>
    /// <returns>The key set holding the sub-keys.</returns>
    /// <exception cref="ArgumentNullException">A strategy is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="masterKey"/> is too short to expand.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The cipher implements no defined algorithm.</exception>
    internal static ArchiveKeys FromMasterKey(
        ReadOnlySpan<byte> masterKey,
        IEncryptionAlgorithmStrategy encryption,
        IChunkHashStrategy chunkHash
    )
    {
        ArgumentNullException.ThrowIfNull(encryption);
        ArgumentNullException.ThrowIfNull(chunkHash);

        var chunkEncryptionLabel = SubKeyLabel(encryption.Id, "chunk-encryption");
        var manifestEncryptionLabel = SubKeyLabel(encryption.Id, "manifest-encryption");
        IEncryptionKey? chunkEncryptionKey = null;
        IEncryptionKey? manifestEncryptionKey = null;

        try
        {
            chunkEncryptionKey = encryption.ExpandKey(masterKey, chunkEncryptionLabel);
            manifestEncryptionKey = encryption.ExpandKey(masterKey, manifestEncryptionLabel);

            return new ArchiveKeys(
                chunkEncryptionKey,
                manifestEncryptionKey,
                chunkHash.ExpandKey(masterKey, Encoding.UTF8.GetBytes(SubKeyLabelPrefix + ChunkHashLabel))
            );
        }
        catch
        {
            manifestEncryptionKey?.Dispose();
            chunkEncryptionKey?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Generates the random master salt that seeds key derivation for a new archive.
    /// </summary>
    /// <returns>A fresh salt of <see cref="EncryptionConstants.SaltSize"/> bytes.</returns>
    public static byte[] GenerateMasterSalt()
    {
        var salt = new byte[EncryptionConstants.SaltSize];
        RandomNumberGenerator.Fill(salt);
        return salt;
    }

    /// <summary>
    /// Wipes every sub-key from memory.
    /// </summary>
    public void Dispose()
    {
        this.ChunkEncryptionKey.Dispose();
        this.ManifestEncryptionKey.Dispose();
        this.ChunkHashKey.Dispose();
    }

    /// <summary>
    /// Builds the HKDF context label of a sub-key.
    /// </summary>
    /// <param name="algorithm">The cipher the sub-key is for.</param>
    /// <param name="purpose">What the sub-key encrypts.</param>
    /// <returns>The UTF-8 label.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    private static byte[] SubKeyLabel(EncryptionAlgorithm algorithm, string purpose)
    {
        var cipher = algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => "aegis-256",
            EncryptionAlgorithm.XChaCha20Poly1305 => "xchacha20-poly1305",
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unknown encryption algorithm."),
        };

        return Encoding.UTF8.GetBytes(SubKeyLabelPrefix + cipher + "/" + purpose);
    }

    /// <summary>
    /// Returns the form of a password that keys are derived from: Unicode normalization form C, so the
    /// same characters typed in either composed or decomposed form derive the same keys.
    /// </summary>
    /// <param name="password">The password as the user typed it.</param>
    /// <returns>The composed password, or the password as typed when it is not valid Unicode.</returns>
    private static string NormalizePassword(string password)
    {
        try
        {
            return password.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return password;
        }
    }
}
