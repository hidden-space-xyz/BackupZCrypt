using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Encodes and decodes the manifest file of an archive. The file is a 34-byte unencrypted preamble
/// header (the <c>BZC</c> signature, the format version, the cipher byte, the key derivation byte,
/// the key derivation cost parameters as three little-endian 32-bit integers, and the 16-byte master
/// salt) that also serves as the AEAD associated data, followed by the nonce of the cipher the header
/// names and the AEAD-encrypted JSON document.
/// </summary>
/// <remarks>
/// This byte layout is the archive format, so it lives in one place, free of file-system access,
/// and is pinned by the committed format fixtures. The format version speaks for the whole archive,
/// the stored chunk layout included: a manifest that does not open with the signature and
/// <see cref="FormatVersion"/> belongs to an archive this version does not read.
/// </remarks>
public static class ManifestCodec
{
    /// <summary>
    /// The version of the archive format this build writes and reads.
    /// </summary>
    public const byte FormatVersion = 1;

    /// <summary>
    /// The number of leading bytes that tell whether this version can open a manifest: the
    /// signature, the format version, the two algorithm identifiers, and the key derivation cost
    /// parameters.
    /// </summary>
    public const int IdentificationSize = KeyDerivationParametersOffset + (3 * sizeof(int));

    /// <summary>
    /// The size in bytes of the unencrypted preamble header that opens a manifest: the signature,
    /// the format version, one encryption algorithm byte, one key derivation byte, the memory,
    /// iteration, and parallelism costs of the key derivation as little-endian 32-bit integers, and
    /// the 16-byte master salt.
    /// </summary>
    public const int PreambleHeaderSize = IdentificationSize + EncryptionConstants.SaltSize;

    /// <summary>
    /// The serializer settings of the manifest document. A member the document requires that is
    /// missing or <see langword="null"/> fails deserialization instead of reaching the backup engine
    /// as a default value.
    /// </summary>
    private static readonly JsonSerializerOptions DocumentSerializerOptions = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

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
    /// The offset of the key derivation cost parameters: the memory size in kibibytes, the number of
    /// iterations, and the degree of parallelism, each a little-endian 32-bit integer.
    /// </summary>
    private const int KeyDerivationParametersOffset = 6;

    /// <summary>
    /// Gets the signature every manifest opens with: the ASCII letters <c>BZC</c>.
    /// </summary>
    private static ReadOnlySpan<byte> Signature => "BZC"u8;

    /// <summary>
    /// Determines whether this version can open the manifest that starts with the given bytes: it
    /// carries the signature and <see cref="FormatVersion"/>, names algorithms this version has, and
    /// records key derivation cost parameters <see cref="KeyDerivationPolicy"/> accepts.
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
            && KeyDerivationPolicy.IsAccepted(
                (KeyDerivationAlgorithm)manifestStart[KeyDerivationOffset],
                ReadKeyDerivationParameters(manifestStart)
            );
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
    /// version, the algorithm identifiers, and the key derivation cost parameters, and splits off the
    /// nonce of the cipher it names.
    /// </summary>
    /// <param name="manifestFile">The complete manifest file.</param>
    /// <returns>
    /// The parsed preamble, or <see langword="null"/> when the manifest is not written in the format
    /// this version reads, names an algorithm this version does not have, or records key derivation
    /// cost parameters outside the range this version accepts.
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
            ReadKeyDerivationParameters(manifestFile),
            manifestFile.Slice(IdentificationSize, EncryptionConstants.SaltSize).ToArray(),
            manifestFile[PreambleHeaderSize..payloadOffset].ToArray(),
            manifestFile[payloadOffset..].ToArray()
        );
    }

    /// <summary>
    /// Decrypts a manifest payload and combines the document with the algorithms, key derivation cost
    /// parameters, and master salt of the preamble, which the ciphertext authenticates as associated
    /// data.
    /// </summary>
    /// <param name="preamble">The manifest preamble.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <param name="encryption">The strategy implementing <see cref="ManifestPreamble.Algorithm"/>.</param>
    /// <returns>The decrypted manifest data, or <see langword="null"/> if decryption or validation failed.</returns>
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
            if (
                !Enum.IsDefined(preamble.Algorithm)
                || !KeyDerivationPolicy.IsAccepted(preamble.KeyDerivation, preamble.KeyDerivationParameters)
            )
            {
                return null;
            }

            if (
                preamble.MasterSalt.Length != EncryptionConstants.SaltSize
                || preamble.Nonce.Length != EncryptionConstants.GetNonceSize(preamble.Algorithm)
                || preamble.EncryptedPayload.Length is 0
            )
            {
                return null;
            }

            var associatedData = BuildPreambleHeader(
                preamble.Algorithm,
                preamble.KeyDerivation,
                preamble.KeyDerivationParameters,
                preamble.MasterSalt
            );

            plaintext = encryption.DecryptChunk(
                preamble.EncryptedPayload,
                encryptionKey,
                preamble.Nonce,
                associatedData
            );

            var document = JsonSerializer.Deserialize<ChunkManifestDocument>(
                plaintext,
                DocumentSerializerOptions
            );

            return document is null || !Enum.IsDefined(document.Compression)
                ? null
                : ToChunkManifestData(preamble, document);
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
    /// Serializes and encrypts a manifest, prefixing it with the preamble header and a freshly
    /// generated nonce.
    /// </summary>
    /// <remarks>
    /// The document is encrypted straight into the returned file, and its serialized form is zeroed
    /// before returning; the returned file is owned by the caller, who should zero it once it has
    /// been written.
    /// </remarks>
    /// <param name="manifestData">The manifest contents to serialize and encrypt.</param>
    /// <param name="masterSalt">The decoded 16-byte master salt recorded in the preamble.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <param name="algorithm">The encryption algorithm recorded in the preamble.</param>
    /// <param name="encryption">The strategy implementing <paramref name="algorithm"/>.</param>
    /// <returns>The complete manifest file.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="masterSalt"/> is not exactly 16 bytes long.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="algorithm"/> is not a defined cipher, or the header names key derivation cost
    /// parameters <see cref="KeyDerivationPolicy"/> does not accept.
    /// </exception>
    public static byte[] Encrypt(
        ChunkManifestData manifestData,
        byte[] masterSalt,
        IEncryptionKey encryptionKey,
        EncryptionAlgorithm algorithm,
        IEncryptionAlgorithmStrategy encryption
    )
    {
        ArgumentNullException.ThrowIfNull(manifestData);
        ArgumentNullException.ThrowIfNull(masterSalt);
        ArgumentNullException.ThrowIfNull(encryptionKey);
        ArgumentNullException.ThrowIfNull(encryption);

        byte[]? manifestBytes = null;

        try
        {
            ChunkManifestDocument document = new(
                manifestData.Header.Compression,
                [
                    .. manifestData
                        .Files.OrderBy(static f => f.OriginalPath, StringComparer.Ordinal)
                        .Select(ToSerializedEntry),
                ],
                manifestData.Directories is { Count: > 0 } directories
                    ? [.. directories.Order(StringComparer.Ordinal)]
                    : null
            );

            manifestBytes = JsonSerializer.SerializeToUtf8Bytes(document, DocumentSerializerOptions);

            var preambleHeader = BuildPreambleHeader(
                algorithm,
                manifestData.Header.KeyDerivationAlgorithm,
                manifestData.Header.KeyDerivationParameters,
                masterSalt
            );

            var nonceSize = EncryptionConstants.GetNonceSize(algorithm);
            var payloadOffset = PreambleHeaderSize + nonceSize;
            var manifestFile = new byte[
                checked(payloadOffset + manifestBytes.Length + EncryptionConstants.GetTagSize(algorithm))
            ];
            var nonce = manifestFile.AsSpan(PreambleHeaderSize, nonceSize);

            preambleHeader.CopyTo(manifestFile, 0);
            RandomNumberGenerator.Fill(nonce);
            encryption.EncryptChunk(
                manifestBytes,
                encryptionKey,
                nonce,
                preambleHeader,
                manifestFile.AsSpan(payloadOffset)
            );

            return manifestFile;
        }
        finally
        {
            if (manifestBytes is not null)
            {
                CryptographicOperations.ZeroMemory(manifestBytes);
            }
        }
    }

    /// <summary>
    /// Builds the fixed-size preamble header that is stored unencrypted at the head of the manifest and also
    /// serves as the AEAD associated data, binding the ciphertext to the format version, the algorithms,
    /// the key derivation cost parameters, and the master salt.
    /// </summary>
    /// <param name="algorithm">The encryption algorithm the manifest is protected with.</param>
    /// <param name="keyDerivation">The key derivation algorithm used to derive the master key.</param>
    /// <param name="keyDerivationParameters">The cost parameters the master key is derived with.</param>
    /// <param name="masterSalt">The 16-byte master salt.</param>
    /// <returns>The assembled preamble header.</returns>
    /// <exception cref="ArgumentException"><paramref name="masterSalt"/> is not exactly 16 bytes long.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="KeyDerivationPolicy"/> does not accept <paramref name="keyDerivationParameters"/>.
    /// </exception>
    private static byte[] BuildPreambleHeader(
        EncryptionAlgorithm algorithm,
        KeyDerivationAlgorithm keyDerivation,
        KeyDerivationParameters keyDerivationParameters,
        byte[] masterSalt
    )
    {
        if (!KeyDerivationPolicy.IsAccepted(keyDerivation, keyDerivationParameters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(keyDerivationParameters),
                keyDerivationParameters,
                "The key derivation cost parameters are outside the range this version accepts."
            );
        }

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

        var parameters = preambleHeader.AsSpan(KeyDerivationParametersOffset);
        BinaryPrimitives.WriteInt32LittleEndian(parameters, keyDerivationParameters.MemorySize);
        BinaryPrimitives.WriteInt32LittleEndian(parameters[sizeof(int)..], keyDerivationParameters.Iterations);
        BinaryPrimitives.WriteInt32LittleEndian(parameters[(2 * sizeof(int))..], keyDerivationParameters.Parallelism);

        masterSalt.CopyTo(preambleHeader, IdentificationSize);
        return preambleHeader;
    }

    /// <summary>
    /// Reads the key derivation cost parameters from the identification bytes of a manifest.
    /// </summary>
    /// <param name="manifestStart">At least the first <see cref="IdentificationSize"/> bytes of the manifest.</param>
    /// <returns>
    /// The parameters as recorded; a value above <see cref="int.MaxValue"/> reads as negative, which
    /// no key derivation function accepts.
    /// </returns>
    private static KeyDerivationParameters ReadKeyDerivationParameters(ReadOnlySpan<byte> manifestStart)
    {
        var parameters = manifestStart[KeyDerivationParametersOffset..IdentificationSize];

        return new KeyDerivationParameters(
            BinaryPrimitives.ReadInt32LittleEndian(parameters),
            BinaryPrimitives.ReadInt32LittleEndian(parameters[sizeof(int)..]),
            BinaryPrimitives.ReadInt32LittleEndian(parameters[(2 * sizeof(int))..])
        );
    }

    /// <summary>
    /// Projects a deserialized manifest document into the in-memory manifest model used by the backup
    /// engine, taking the algorithms, the key derivation cost parameters, and the master salt from the
    /// preamble.
    /// </summary>
    /// <param name="preamble">The preamble the document was decrypted under.</param>
    /// <param name="document">The document deserialized from the decrypted manifest payload.</param>
    /// <returns>The equivalent manifest data.</returns>
    /// <exception cref="InvalidDataException">An entry's chunk list holds an empty reference.</exception>
    private static ChunkManifestData ToChunkManifestData(
        ManifestPreamble preamble,
        ChunkManifestDocument document
    )
    {
        return new ChunkManifestData(
            new ManifestHeader(
                preamble.Algorithm,
                preamble.KeyDerivation,
                preamble.KeyDerivationParameters,
                document.Compression
            ),
            Convert.ToBase64String(preamble.MasterSalt),
            document.Files.ConvertAll(static f => new ChunkManifestFileEntry(
                f.OriginalPath,
                f.TotalSize,
                f.Chunks.Any(static chunk => chunk is null)
                    ? throw new InvalidDataException("Manifest chunk list holds an empty reference.")
                    : [.. f.Chunks],
                f.LastWriteTimeUtc,
                f.Attributes,
                f.UnixMode
            )),
            document.Directories is { } directories ? [.. directories] : null
        );
    }

    /// <summary>
    /// Projects an in-memory entry onto its on-disk shape.
    /// </summary>
    /// <param name="entry">The entry to serialize.</param>
    /// <returns>The serialized entry.</returns>
    private static ChunkManifestFileEntrySerialized ToSerializedEntry(ChunkManifestFileEntry entry)
    {
        return new ChunkManifestFileEntrySerialized(
            entry.OriginalPath,
            entry.TotalSize,
            entry.LastWriteTimeUtc,
            [.. entry.Chunks],
            entry.Attributes,
            entry.UnixMode
        );
    }
}
