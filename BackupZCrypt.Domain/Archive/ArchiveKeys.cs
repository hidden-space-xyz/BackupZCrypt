using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The key schedule of an archive: the purpose-bound sub-keys expanded for chunk encryption and the
/// manifest from the master key derived from the password and the master salt, and the key check
/// value expanded beside them. Disposing the set wipes every key it holds.
/// </summary>
/// <remarks>
/// Every archive is keyed this way, so the sub-key and key check labels, the HKDF-Expand over SHA-256
/// they are expanded with, and the password normalization are part of the format and are pinned by
/// the committed format fixtures. The master key only lives on the stack while the sub-keys are
/// expanded from it, and the sub-keys are created by the archive's cipher, which keeps their bytes
/// out of reach of the rest of the application.
/// </remarks>
public sealed class ArchiveKeys : IDisposable
{
    /// <summary>
    /// The length in bytes of the master key.
    /// </summary>
    private const int KeySizeBytes = EncryptionConstants.KeySize / 8;

    /// <summary>
    /// The key check value expanded from the master key.
    /// </summary>
    private readonly byte[] keyCheck;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArchiveKeys"/> class, taking ownership of every key.
    /// </summary>
    /// <param name="chunkEncryptionKey">The sub-key chunk contents are encrypted with.</param>
    /// <param name="manifestEncryptionKey">The sub-key the manifest is encrypted with.</param>
    /// <param name="keyCheck">The key check value expanded from the same master key.</param>
    private ArchiveKeys(IEncryptionKey chunkEncryptionKey, IEncryptionKey manifestEncryptionKey, byte[] keyCheck)
    {
        this.ChunkEncryptionKey = chunkEncryptionKey;
        this.ManifestEncryptionKey = manifestEncryptionKey;
        this.keyCheck = keyCheck;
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
    /// Gets the key check value a manifest records in its preamble: HKDF-Expand over SHA-256 of the
    /// master key under the <c>key-check</c> label.
    /// </summary>
    /// <remarks>
    /// It tells a wrong password apart from a damaged manifest before anything is decrypted, and it
    /// commits the manifest to one master key, which the tag of XChaCha20-Poly1305 does not. It
    /// reveals nothing the authentication tag of the manifest does not already: both let a password be
    /// tested offline only at the cost of the key derivation function.
    /// </remarks>
    public ReadOnlySpan<byte> KeyCheck => this.keyCheck;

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
    /// <param name="encryption">The strategy implementing the archive's cipher, which creates the sub-keys.</param>
    /// <returns>The derived key set, owned by the caller.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ArchiveKeys Derive(
        string password,
        byte[] masterSalt,
        IKeyDerivationAlgorithmStrategy keyDerivation,
        IEncryptionAlgorithmStrategy encryption
    )
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(masterSalt);
        ArgumentNullException.ThrowIfNull(keyDerivation);
        ArgumentNullException.ThrowIfNull(encryption);

        Span<byte> masterKey = stackalloc byte[KeySizeBytes];

        try
        {
            keyDerivation.DeriveKey(NormalizePassword(password), masterSalt, masterKey);
            return FromMasterKey(masterKey, encryption);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    /// <summary>
    /// Expands the purpose-bound sub-keys and the key check value from a master key with HKDF-Expand
    /// over SHA-256.
    /// </summary>
    /// <remarks>
    /// Only the expand step is applied because the master key is already a full-length output of a
    /// password-based KDF; the context label is what keeps each sub-key and the key check value bound
    /// to one purpose and independent of the others. A sub-key already expanded is disposed of if a
    /// later one fails, so no key survives an error.
    /// </remarks>
    /// <param name="masterKey">The master key, which stays owned by the caller.</param>
    /// <param name="encryption">The strategy implementing the archive's cipher, which creates the sub-keys.</param>
    /// <returns>The key set holding the sub-keys.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="encryption"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="masterKey"/> is too short to expand.</exception>
    internal static ArchiveKeys FromMasterKey(ReadOnlySpan<byte> masterKey, IEncryptionAlgorithmStrategy encryption)
    {
        ArgumentNullException.ThrowIfNull(encryption);

        var keyCheck = new byte[EncryptionConstants.KeyCheckSize];
        HKDF.Expand(HashAlgorithmName.SHA256, masterKey, keyCheck, "key-check"u8);

        var chunkEncryptionKey = encryption.ExpandKey(masterKey, "chunk-encryption"u8);

        try
        {
            return new ArchiveKeys(
                chunkEncryptionKey,
                encryption.ExpandKey(masterKey, "manifest-encryption"u8),
                keyCheck
            );
        }
        catch
        {
            chunkEncryptionKey.Dispose();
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
    /// Determines whether a key check value read from a manifest was expanded from the same master
    /// key as this set, comparing in constant time.
    /// </summary>
    /// <param name="recordedKeyCheck">The key check value the manifest records.</param>
    /// <returns><see langword="true"/> when the value equals <see cref="KeyCheck"/>.</returns>
    public bool Matches(ReadOnlySpan<byte> recordedKeyCheck)
    {
        return CryptographicOperations.FixedTimeEquals(this.keyCheck, recordedKeyCheck);
    }

    /// <summary>
    /// Wipes every sub-key from memory.
    /// </summary>
    public void Dispose()
    {
        this.ChunkEncryptionKey.Dispose();
        this.ManifestEncryptionKey.Dispose();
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
