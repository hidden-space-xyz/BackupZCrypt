using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Encodes and decodes the manifest file of an archive. The file is a 54-byte unencrypted preamble
/// header (the <c>BZC</c> signature, the format version, the cipher byte, the key derivation byte,
/// the 16-byte master salt, and the 32-byte key check value) that also serves as the AEAD associated
/// data, followed by the nonce of the cipher the header names and the AEAD-encrypted document.
/// </summary>
/// <remarks>
/// <para>
/// This byte layout is the archive format, so it lives in one place, free of file-system access,
/// and is pinned by the committed format fixtures. The format version speaks for the whole archive,
/// the stored chunk layout included: a manifest that does not open with the signature and
/// <see cref="FormatVersion"/> belongs to an archive this version does not read.
/// </para>
/// <para>
/// The plaintext is the <see cref="ChunkManifestDocument"/> in deterministic CBOR followed by zero
/// bytes up to the length <see cref="PackPadding.GetPaddedLength"/> gives, so the size of a manifest,
/// like that of a pack, reveals only roughly how much it holds.
/// </para>
/// </remarks>
public static class ManifestCodec
{
    /// <summary>
    /// The version of the archive format this build writes and reads.
    /// </summary>
    public const byte FormatVersion = 3;

    /// <summary>
    /// The number of leading bytes that tell whether this version can open a manifest: the
    /// signature, the format version, and the two algorithm identifiers.
    /// </summary>
    public const int IdentificationSize = 6;

    /// <summary>
    /// The size in bytes of the unencrypted preamble header that opens a manifest: the signature,
    /// the format version, one encryption algorithm byte, one key derivation byte, the 16-byte
    /// master salt, and the 32-byte key check value.
    /// </summary>
    public const int PreambleHeaderSize =
        IdentificationSize + EncryptionConstants.SaltSize + EncryptionConstants.KeyCheckSize;

    /// <summary>
    /// The offset of the format version, right behind the signature.
    /// </summary>
    private const int VersionOffset = 3;

    /// <summary>
    /// The offset of the encryption algorithm byte.
    /// </summary>
    private const int AlgorithmOffset = 4;

    /// <summary>
    /// The offset of the key derivation algorithm byte.
    /// </summary>
    private const int KeyDerivationOffset = 5;

    /// <summary>
    /// The offset of the key check value, right behind the master salt.
    /// </summary>
    private const int KeyCheckOffset = IdentificationSize + EncryptionConstants.SaltSize;

    /// <summary>
    /// Gets the signature every manifest opens with: the ASCII letters <c>BZC</c>.
    /// </summary>
    private static ReadOnlySpan<byte> Signature => "BZC"u8;

    /// <summary>
    /// Determines whether this version can open the manifest that starts with the given bytes: it
    /// carries the signature and <see cref="FormatVersion"/>, and names algorithms this version has.
    /// </summary>
    /// <param name="manifestStart">The first bytes of the manifest file.</param>
    /// <returns>
    /// <see langword="true"/> when at least <see cref="IdentificationSize"/> bytes are given and
    /// they identify a manifest this version reads.
    /// </returns>
    public static bool IsSupported(ReadOnlySpan<byte> manifestStart)
    {
        return manifestStart.Length >= IdentificationSize
            && manifestStart[..Signature.Length].SequenceEqual(Signature)
            && manifestStart[VersionOffset] == FormatVersion
            && Enum.IsDefined((EncryptionAlgorithm)manifestStart[AlgorithmOffset])
            && Enum.IsDefined((KeyDerivationAlgorithm)manifestStart[KeyDerivationOffset]);
    }

    /// <summary>
    /// Identifies the cipher of the manifest that starts with the given bytes, when this version can
    /// open it as <see cref="IsSupported"/> decides.
    /// </summary>
    /// <param name="manifestStart">The first bytes of the manifest file.</param>
    /// <param name="algorithm">The cipher the manifest names, or the default value when it is not supported.</param>
    /// <returns>
    /// <see langword="true"/> when at least <see cref="IdentificationSize"/> bytes are given and
    /// they identify a manifest this version reads.
    /// </returns>
    public static bool TryIdentify(ReadOnlySpan<byte> manifestStart, out EncryptionAlgorithm algorithm)
    {
        var supported = IsSupported(manifestStart);
        algorithm = supported ? (EncryptionAlgorithm)manifestStart[AlgorithmOffset] : default;
        return supported;
    }

    /// <summary>
    /// Gets the length of the shortest manifest a cipher can produce: the preamble header followed by
    /// the cipher's nonce and authentication tag.
    /// </summary>
    /// <param name="algorithm">The cipher the manifest is encrypted with.</param>
    /// <returns>The minimum manifest length in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    public static int GetMinimumManifestSize(EncryptionAlgorithm algorithm)
    {
        return PreambleHeaderSize
            + EncryptionConstants.GetNonceSize(algorithm)
            + EncryptionConstants.GetTagSize(algorithm);
    }

    /// <summary>
    /// Parses the unencrypted preamble of a manifest file, validating the signature, the format
    /// version, and the algorithm identifiers, and splits off the nonce of the cipher it names.
    /// </summary>
    /// <param name="manifestFile">The complete manifest file.</param>
    /// <returns>
    /// The parsed preamble, or <see langword="null"/> when the manifest is not written in the format
    /// this version reads or names an algorithm this version does not have.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The file is too short to hold a preamble, or the nonce of the cipher it names.
    /// </exception>
    public static ManifestPreamble? ReadPreamble(ReadOnlySpan<byte> manifestFile)
    {
        if (manifestFile.Length < PreambleHeaderSize)
        {
            throw new InvalidDataException("Manifest is too short to hold a preamble.");
        }

        if (!TryIdentify(manifestFile, out var algorithm))
        {
            return null;
        }

        var payloadOffset = PreambleHeaderSize + EncryptionConstants.GetNonceSize(algorithm);

        if (manifestFile.Length < payloadOffset)
        {
            throw new InvalidDataException("Manifest is too short to hold a preamble and a nonce.");
        }

        return new ManifestPreamble(
            algorithm,
            (KeyDerivationAlgorithm)manifestFile[KeyDerivationOffset],
            manifestFile.Slice(IdentificationSize, EncryptionConstants.SaltSize).ToArray(),
            manifestFile.Slice(KeyCheckOffset, EncryptionConstants.KeyCheckSize).ToArray(),
            manifestFile[PreambleHeaderSize..payloadOffset].ToArray(),
            manifestFile[payloadOffset..].ToArray()
        );
    }

    /// <summary>
    /// Decrypts a manifest payload and combines the document with the algorithms and master salt of
    /// the preamble, which the ciphertext authenticates as associated data.
    /// </summary>
    /// <remarks>
    /// The caller compares the key check value of the preamble with its keys first, with
    /// <see cref="ArchiveKeys.Matches"/>, so a manifest that only opens under another master key is
    /// never decrypted.
    /// </remarks>
    /// <param name="preamble">The manifest preamble.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <param name="encryption">The strategy implementing <see cref="ManifestPreamble.Algorithm"/>.</param>
    /// <returns>
    /// The decrypted manifest data, or <see langword="null"/> if decryption failed or the plaintext
    /// is not a document padded as this version writes it.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChunkManifestData? Decrypt(
        ManifestPreamble preamble,
        IEncryptionKey encryptionKey,
        IEncryptionAlgorithmStrategy encryption
    )
    {
        ArgumentNullException.ThrowIfNull(preamble);
        ArgumentNullException.ThrowIfNull(encryptionKey);
        ArgumentNullException.ThrowIfNull(encryption);

        byte[]? plaintext = null;

        try
        {
            if (!Enum.IsDefined(preamble.Algorithm) || !Enum.IsDefined(preamble.KeyDerivation))
            {
                return null;
            }

            if (
                preamble.MasterSalt.Length != EncryptionConstants.SaltSize
                || preamble.KeyCheck.Length != EncryptionConstants.KeyCheckSize
                || preamble.Nonce.Length != EncryptionConstants.GetNonceSize(preamble.Algorithm)
                || preamble.EncryptedPayload.Length is 0
            )
            {
                return null;
            }

            var associatedData = BuildPreambleHeader(
                preamble.Algorithm,
                preamble.KeyDerivation,
                preamble.MasterSalt,
                preamble.KeyCheck
            );

            plaintext = encryption.DecryptChunk(
                preamble.EncryptedPayload,
                encryptionKey,
                preamble.Nonce,
                associatedData
            );

            CanonicalCborReader reader = new(plaintext);
            var document = ChunkManifestDocument.ReadFrom(ref reader);

            return IsPaddedDocument(plaintext, reader.BytesConsumed) && Enum.IsDefined(document.Compression)
                ? ToChunkManifestData(preamble, document)
                : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    /// <summary>
    /// Encodes, pads, and encrypts a manifest, prefixing it with the preamble header and a freshly
    /// generated nonce.
    /// </summary>
    /// <remarks>
    /// The document is encrypted straight into the returned file, and its encoded form is zeroed
    /// before returning; the returned file is owned by the caller, who should zero it once it has
    /// been written. Each call draws a new nonce, so encrypting the same manifest twice yields two
    /// different files.
    /// </remarks>
    /// <param name="manifestData">The manifest contents to encode and encrypt.</param>
    /// <param name="masterSalt">The decoded 16-byte master salt recorded in the preamble.</param>
    /// <param name="keys">
    /// The archive's keys: the manifest is encrypted with their manifest sub-key and the preamble
    /// records their key check value.
    /// </param>
    /// <param name="algorithm">The encryption algorithm recorded in the preamble.</param>
    /// <param name="encryption">The strategy implementing <paramref name="algorithm"/>.</param>
    /// <returns>The complete manifest file.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="masterSalt"/> is not exactly 16 bytes long, or the manifest records a chunk
    /// hash, a pack name, or a chunk location this format cannot hold.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    public static byte[] Encrypt(
        ChunkManifestData manifestData,
        byte[] masterSalt,
        ArchiveKeys keys,
        EncryptionAlgorithm algorithm,
        IEncryptionAlgorithmStrategy encryption
    )
    {
        ArgumentNullException.ThrowIfNull(manifestData);
        ArgumentNullException.ThrowIfNull(masterSalt);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(encryption);

        using CanonicalCborWriter writer = new();

        new ChunkManifestDocument(
            manifestData.Header.Compression,
            [.. manifestData.Files.OrderBy(static f => f.OriginalPath, StringComparer.Ordinal)],
            [.. (manifestData.Directories ?? []).Order(StringComparer.Ordinal)]
        ).WriteTo(writer);

        writer.PadWithZerosTo(PackPadding.GetPaddedLength(writer.Length));

        var preambleHeader = BuildPreambleHeader(
            algorithm,
            manifestData.Header.KeyDerivationAlgorithm,
            masterSalt,
            keys.KeyCheck
        );

        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);
        var payloadOffset = PreambleHeaderSize + nonceSize;
        var manifestFile = new byte[
            checked(payloadOffset + writer.Length + EncryptionConstants.GetTagSize(algorithm))
        ];
        var nonce = manifestFile.AsSpan(PreambleHeaderSize, nonceSize);

        preambleHeader.CopyTo(manifestFile, 0);
        RandomNumberGenerator.Fill(nonce);
        encryption.EncryptChunk(
            writer.WrittenSpan,
            keys.ManifestEncryptionKey,
            nonce,
            preambleHeader,
            manifestFile.AsSpan(payloadOffset)
        );

        return manifestFile;
    }

    /// <summary>
    /// Builds the fixed-size preamble header that is stored unencrypted at the head of the manifest and
    /// also serves as the AEAD associated data, binding the ciphertext to the format version, the
    /// algorithms, the master salt, and the key check value.
    /// </summary>
    /// <param name="algorithm">The encryption algorithm the manifest is protected with.</param>
    /// <param name="keyDerivation">The key derivation algorithm used to derive the master key.</param>
    /// <param name="masterSalt">The 16-byte master salt.</param>
    /// <param name="keyCheck">
    /// The key check value, exactly <see cref="EncryptionConstants.KeyCheckSize"/> bytes long as every
    /// caller already ensures: <see cref="ArchiveKeys.KeyCheck"/> always is, and
    /// <see cref="Decrypt"/> refuses a preamble whose value is not.
    /// </param>
    /// <returns>The assembled preamble header.</returns>
    /// <exception cref="ArgumentException"><paramref name="masterSalt"/> is not exactly 16 bytes long.</exception>
    private static byte[] BuildPreambleHeader(
        EncryptionAlgorithm algorithm,
        KeyDerivationAlgorithm keyDerivation,
        ReadOnlySpan<byte> masterSalt,
        ReadOnlySpan<byte> keyCheck
    )
    {
        if (masterSalt.Length != EncryptionConstants.SaltSize)
        {
            throw new ArgumentException(
                "Manifest master salt must be exactly 16 bytes.",
                nameof(masterSalt)
            );
        }

        var preambleHeader = new byte[PreambleHeaderSize];
        Signature.CopyTo(preambleHeader);
        preambleHeader[VersionOffset] = FormatVersion;
        preambleHeader[AlgorithmOffset] = (byte)algorithm;
        preambleHeader[KeyDerivationOffset] = (byte)keyDerivation;
        masterSalt.CopyTo(preambleHeader.AsSpan(IdentificationSize));
        keyCheck.CopyTo(preambleHeader.AsSpan(KeyCheckOffset));
        return preambleHeader;
    }

    /// <summary>
    /// Determines whether a plaintext is a document of the given length followed by exactly the zero
    /// bytes that pad it to <see cref="PackPadding.GetPaddedLength"/>, the only padding this version
    /// writes.
    /// </summary>
    /// <param name="plaintext">The decrypted plaintext.</param>
    /// <param name="documentLength">The length of the document at its start.</param>
    /// <returns><see langword="true"/> when the plaintext is padded as this version pads it.</returns>
    private static bool IsPaddedDocument(ReadOnlySpan<byte> plaintext, int documentLength)
    {
        return plaintext.Length == PackPadding.GetPaddedLength(documentLength)
            && !plaintext[documentLength..].ContainsAnyExcept((byte)0);
    }

    /// <summary>
    /// Projects a decoded manifest document into the in-memory manifest model used by the backup
    /// engine, taking the algorithms and the master salt from the preamble.
    /// </summary>
    /// <param name="preamble">The preamble the document was decrypted under.</param>
    /// <param name="document">The document decoded from the decrypted manifest payload.</param>
    /// <returns>The equivalent manifest data.</returns>
    private static ChunkManifestData ToChunkManifestData(
        ManifestPreamble preamble,
        ChunkManifestDocument document
    )
    {
        return new ChunkManifestData(
            new ManifestHeader(preamble.Algorithm, preamble.KeyDerivation, document.Compression),
            Convert.ToBase64String(preamble.MasterSalt),
            document.Files,
            document.Directories is { Count: > 0 } directories ? directories : null
        );
    }
}
