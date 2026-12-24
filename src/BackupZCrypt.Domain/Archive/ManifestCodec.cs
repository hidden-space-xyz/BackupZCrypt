using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Encodes and decodes the manifest file of an archive. The file is a 30-byte unencrypted preamble
/// header (the <c>BZC</c> signature, the format version, the cipher byte, the key derivation byte,
/// the key derivation memory and iteration costs as two little-endian 32-bit integers, and the
/// 16-byte master salt) that also serves as the AEAD associated data, followed by the nonce of the
/// cipher the header names and the AEAD-encrypted payload.
/// </summary>
/// <remarks>
/// <para>
/// The payload is the JSON document compressed into one or more consecutive Zstandard frames, behind
/// two little-endian 32-bit integers that give the length of the document and of its frames
/// together, and padded with zero bytes to the length <see cref="LengthPadding"/> gives. Compression
/// shrinks the document several times, since its property names, pack names, and timestamps repeat
/// throughout, and the padding, being encrypted with the document, keeps the size of the file from
/// telling more than roughly how much it lists, whatever the document compressed to.
/// </para>
/// <para>
/// A reader decompresses the frames as one document, wherever each of them ends. The writer ends one
/// every few mebibytes, so what it holds uncompressed does not grow with the document.
/// </para>
/// <para>
/// This byte layout is the archive format, so it lives in one place, free of file-system access,
/// and is pinned by the committed format fixtures. The format version speaks for the whole archive,
/// the stored chunk layout included: a manifest that does not open with the signature and
/// <see cref="FormatVersion"/> belongs to an archive this version does not read.
/// </para>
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
    public const int IdentificationSize = KeyDerivationParametersOffset + (2 * sizeof(int));

    /// <summary>
    /// The size in bytes of the unencrypted preamble header that opens a manifest: the signature,
    /// the format version, one encryption algorithm byte, one key derivation byte, the memory and
    /// iteration costs of the key derivation as little-endian 32-bit integers, and the 16-byte master
    /// salt.
    /// </summary>
    public const int PreambleHeaderSize = IdentificationSize + EncryptionConstants.SaltSize;

    /// <summary>
    /// The size in bytes of the lengths that open the decrypted payload: the length of the JSON
    /// document and the length of the compressed frames that hold it, as little-endian 32-bit
    /// integers.
    /// </summary>
    public const int PayloadHeaderSize = 2 * sizeof(int);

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
    /// The offset of the key derivation cost parameters: the memory size in kibibytes and the number
    /// of iterations, each a little-endian 32-bit integer.
    /// </summary>
    private const int KeyDerivationParametersOffset = 6;

    /// <summary>
    /// The size in bytes of the segments the document is serialized in, each compressed into a frame
    /// of its own.
    /// </summary>
    private const int DocumentSegmentSize = 4 * 1024 * 1024;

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
    /// the cipher's nonce, the lengths that open the payload, and the authentication tag.
    /// </summary>
    /// <param name="algorithm">The cipher the manifest is encrypted with.</param>
    /// <returns>The minimum manifest length in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    public static int GetMinimumManifestSize(EncryptionAlgorithm algorithm)
    {
        return PreambleHeaderSize
            + EncryptionConstants.GetNonceSize(algorithm)
            + PayloadHeaderSize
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
    /// Decrypts a manifest payload, decompresses the document it holds, and combines the document
    /// with the algorithms, key derivation cost parameters, and master salt of the preamble, which the
    /// ciphertext authenticates as associated data.
    /// </summary>
    /// <remarks>
    /// The payload is authenticated before anything in it is read, and the document is decompressed
    /// into exactly the length the payload declares for it, so frames that would expand further are
    /// refused rather than read to their end.
    /// </remarks>
    /// <param name="preamble">The manifest preamble.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <param name="encryption">The strategy implementing <see cref="ManifestPreamble.Algorithm"/>.</param>
    /// <param name="compression">The compressor the document was compressed with.</param>
    /// <returns>The decrypted manifest data, or <see langword="null"/> if decryption or validation failed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChunkManifestData? Decrypt(
        ManifestPreamble preamble,
        IEncryptionKey encryptionKey,
        IEncryptionAlgorithmStrategy encryption,
        ICompressionStrategy compression
    )
    {
        ArgumentNullException.ThrowIfNull(preamble);
        ArgumentNullException.ThrowIfNull(encryptionKey);
        ArgumentNullException.ThrowIfNull(encryption);
        ArgumentNullException.ThrowIfNull(compression);

        byte[]? payload = null;
        byte[]? documentBytes = null;

        try
        {
            var tagSize = EncryptionConstants.GetTagSize(preamble.Algorithm);

            if (preamble.EncryptedPayload.Length < tagSize + PayloadHeaderSize)
            {
                return null;
            }

            var associatedData = BuildPreambleHeader(
                preamble.Algorithm,
                preamble.KeyDerivation,
                preamble.KeyDerivationParameters,
                preamble.MasterSalt
            );

            payload = new byte[preamble.EncryptedPayload.Length - tagSize];
            encryption.DecryptChunk(
                preamble.EncryptedPayload,
                encryptionKey,
                preamble.Nonce,
                associatedData,
                payload
            );

            documentBytes = DecompressDocument(payload, compression);

            if (documentBytes is null)
            {
                return null;
            }

            var document = JsonSerializer.Deserialize(
                documentBytes,
                ManifestDocumentJsonContext.Default.ChunkManifestDocument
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
            if (payload is not null)
            {
                CryptographicOperations.ZeroMemory(payload);
            }

            if (documentBytes is not null)
            {
                CryptographicOperations.ZeroMemory(documentBytes);
            }
        }
    }

    /// <summary>
    /// Serializes, compresses, pads, and encrypts a manifest, prefixing it with the preamble header
    /// and a freshly generated nonce.
    /// </summary>
    /// <remarks>
    /// The payload is encrypted straight into the returned file, and the serialized document and every
    /// intermediate copy of it are zeroed before returning; the returned file is owned by the caller,
    /// who should zero it once it has been written.
    /// </remarks>
    /// <param name="manifestData">
    /// The manifest contents to serialize and encrypt, whose header names the cipher and the key
    /// derivation the preamble records, along with its master salt.
    /// </param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <param name="encryption">The strategy implementing the cipher the manifest header names.</param>
    /// <param name="compression">The compressor the document is compressed with.</param>
    /// <returns>The complete manifest file.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The master salt is not exactly 16 bytes long.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The header names a cipher or a compression mode that is not defined, or key derivation cost
    /// parameters <see cref="KeyDerivationPolicy"/> does not accept.
    /// </exception>
    /// <exception cref="InvalidOperationException">The document is longer than the format can record.</exception>
    public static byte[] Encrypt(
        ChunkManifestData manifestData,
        IEncryptionKey encryptionKey,
        IEncryptionAlgorithmStrategy encryption,
        ICompressionStrategy compression
    )
    {
        ArgumentNullException.ThrowIfNull(manifestData);
        ArgumentNullException.ThrowIfNull(encryptionKey);
        ArgumentNullException.ThrowIfNull(encryption);
        ArgumentNullException.ThrowIfNull(compression);

        if (!Enum.IsDefined(manifestData.Header.Compression))
        {
            throw new ArgumentOutOfRangeException(
                nameof(manifestData),
                manifestData.Header.Compression,
                "The compression mode is not defined."
            );
        }

        var algorithm = manifestData.Header.EncryptionAlgorithm;
        byte[]? payload = null;

        try
        {
            var document = new ChunkManifestDocument(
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

            var preambleHeader = BuildPreambleHeader(
                algorithm,
                manifestData.Header.KeyDerivationAlgorithm,
                manifestData.Header.KeyDerivationParameters,
                manifestData.MasterSalt
            );

            payload = BuildPayload(document, compression);

            var nonceSize = EncryptionConstants.GetNonceSize(algorithm);
            var payloadOffset = PreambleHeaderSize + nonceSize;
            var manifestFile = new byte[
                checked(payloadOffset + payload.Length + EncryptionConstants.GetTagSize(algorithm))
            ];
            var nonce = manifestFile.AsSpan(PreambleHeaderSize, nonceSize);

            preambleHeader.CopyTo(manifestFile, 0);
            RandomNumberGenerator.Fill(nonce);
            encryption.EncryptChunk(
                payload,
                encryptionKey,
                nonce,
                preambleHeader,
                manifestFile.AsSpan(payloadOffset)
            );

            return manifestFile;
        }
        finally
        {
            if (payload is not null)
            {
                CryptographicOperations.ZeroMemory(payload);
            }
        }
    }

    /// <summary>
    /// Builds the payload a manifest encrypts: the lengths of the document and of its compressed
    /// frames, the frames, and zero bytes up to the padded length.
    /// </summary>
    /// <param name="document">The document to serialize.</param>
    /// <param name="compression">The compressor the document is compressed with.</param>
    /// <returns>The payload, which the caller owns and must zero.</returns>
    /// <exception cref="InvalidOperationException">The document is longer than the format can record.</exception>
    private static byte[] BuildPayload(ChunkManifestDocument document, ICompressionStrategy compression)
    {
        using var compressor = new DocumentCompressor(compression);

        using (var writer = new Utf8JsonWriter(compressor, new JsonWriterOptions { SkipValidation = true }))
        {
            JsonSerializer.Serialize(
                writer,
                document,
                ManifestDocumentJsonContext.Default.ChunkManifestDocument
            );
        }

        compressor.CompressSegment();

        var framesLength = compressor.Frames.Sum(static frame => frame.Length);
        var payload = new byte[LengthPadding.GetPaddedLength(checked(PayloadHeaderSize + framesLength))];

        BinaryPrimitives.WriteInt32LittleEndian(payload, compressor.DocumentLength);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(sizeof(int)), framesLength);

        var offset = PayloadHeaderSize;

        foreach (var frame in compressor.Frames)
        {
            frame.CopyTo(payload, offset);
            offset += frame.Length;
        }

        return payload;
    }

    /// <summary>
    /// Reads the lengths at the start of a decrypted payload and decompresses the document into
    /// exactly the length declared for it.
    /// </summary>
    /// <param name="payload">The decrypted payload.</param>
    /// <param name="compression">The compressor the document was compressed with.</param>
    /// <returns>
    /// The serialized document, which the caller owns and must zero, or <see langword="null"/> when
    /// the lengths are impossible or the frames do not decompress to the declared length.
    /// </returns>
    /// <exception cref="InvalidDataException">The frames are not valid compressed data or expand past the declared length.</exception>
    private static byte[]? DecompressDocument(ReadOnlySpan<byte> payload, ICompressionStrategy compression)
    {
        var documentLength = BinaryPrimitives.ReadInt32LittleEndian(payload);
        var frameLength = BinaryPrimitives.ReadInt32LittleEndian(payload[sizeof(int)..]);

        if (
            documentLength <= 0
            || documentLength > Array.MaxLength
            || frameLength <= 0
            || frameLength > payload.Length - PayloadHeaderSize
        )
        {
            return null;
        }

        var document = new byte[documentLength];

        try
        {
            if (compression.Decompress(payload.Slice(PayloadHeaderSize, frameLength), document) == documentLength)
            {
                return document;
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(document);
            throw;
        }

        CryptographicOperations.ZeroMemory(document);
        return null;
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
            BinaryPrimitives.ReadInt32LittleEndian(parameters[sizeof(int)..])
        );
    }

    /// <summary>
    /// Projects a deserialized manifest document into the in-memory manifest model used by the backup
    /// engine, taking the algorithms, the key derivation cost parameters, and the master salt from the
    /// preamble.
    /// </summary>
    /// <remarks>
    /// The deserializer reads every pack name the document records into a string of its own, so the
    /// references to one pack would otherwise hold as many copies of its name as it holds chunks; the
    /// projection keeps one string per pack instead.
    /// </remarks>
    /// <param name="preamble">The preamble the document was decrypted under.</param>
    /// <param name="document">The document deserialized from the decrypted manifest payload.</param>
    /// <returns>The equivalent manifest data.</returns>
    /// <exception cref="InvalidDataException">An entry's chunk list holds an empty reference.</exception>
    private static ChunkManifestData ToChunkManifestData(
        ManifestPreamble preamble,
        ChunkManifestDocument document
    )
    {
        var packNames = new Dictionary<string, string>(StringComparer.Ordinal);

        return new ChunkManifestData(
            new ManifestHeader(
                preamble.Algorithm,
                preamble.KeyDerivation,
                preamble.KeyDerivationParameters,
                document.Compression
            ),
            preamble.MasterSalt,
            document.Files.ConvertAll(f => new ChunkManifestFileEntry(
                f.OriginalPath,
                WithSharedPackNames(f.Chunks, packNames),
                f.LastWriteTimeUtc,
                f.Attributes,
                f.UnixMode
            )),
            document.Directories is { } directories ? [.. directories] : null
        );
    }

    /// <summary>
    /// Copies the chunk references of one entry, pointing each at the one string kept for its pack's
    /// name.
    /// </summary>
    /// <param name="chunks">The chunk references the document records for the entry.</param>
    /// <param name="packNames">The string kept for every pack name read so far, extended with the entry's packs.</param>
    /// <returns>The entry's chunk references, in order.</returns>
    /// <exception cref="InvalidDataException">The chunk list holds an empty reference.</exception>
    private static ChunkManifestChunkRef[] WithSharedPackNames(
        List<ChunkManifestChunkRef> chunks,
        Dictionary<string, string> packNames
    )
    {
        var shared = new ChunkManifestChunkRef[chunks.Count];

        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index] ?? throw new InvalidDataException("Manifest chunk list holds an empty reference.");

            if (!packNames.TryGetValue(chunk.Pack, out var packName))
            {
                packName = chunk.Pack;
                packNames.Add(packName, packName);
            }

            shared[index] = ReferenceEquals(packName, chunk.Pack) ? chunk : chunk with { Pack = packName };
        }

        return shared;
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
            entry.LastWriteTimeUtc,
            [.. entry.Chunks],
            entry.Attributes,
            entry.UnixMode
        );
    }

    /// <summary>
    /// Takes the document as the serializer writes it and compresses every segment it fills into a
    /// frame of its own.
    /// </summary>
    /// <remarks>
    /// The segment, the buffers it is compressed into, and the frames are zeroed when they are replaced
    /// or released, even if the document could not be written to its end.
    /// </remarks>
    /// <param name="compression">The compressor the document is compressed with.</param>
    private sealed class DocumentCompressor(ICompressionStrategy compression) : IBufferWriter<byte>, IDisposable
    {
        /// <summary>
        /// The segment being filled.
        /// </summary>
        private byte[] segment = ArrayPool<byte>.Shared.Rent(DocumentSegmentSize);

        /// <summary>
        /// The number of bytes written to <see cref="segment"/>.
        /// </summary>
        private int segmentLength;

        /// <summary>
        /// Gets the frames of the segments compressed so far, in order.
        /// </summary>
        public List<byte[]> Frames { get; } = [];

        /// <summary>
        /// Gets the number of bytes of the document compressed so far.
        /// </summary>
        public int DocumentLength { get; private set; }

        /// <inheritdoc/>
        public void Advance(int count)
        {
            this.segmentLength += count;
        }

        /// <summary>
        /// Gets the rest of the segment. A segment with less room than asked for is compressed and
        /// started over, and replaced by a longer one when even an empty one is too short.
        /// </summary>
        /// <param name="sizeHint">The number of bytes the caller needs room for.</param>
        /// <returns>The memory to write to, of at least <paramref name="sizeHint"/> bytes and never empty.</returns>
        /// <exception cref="InvalidOperationException">The document is longer than the format can record.</exception>
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            if (this.segment.Length - this.segmentLength < Math.Max(sizeHint, 1))
            {
                this.CompressSegment();

                if (this.segment.Length < sizeHint)
                {
                    var longerSegment = ArrayPool<byte>.Shared.Rent(sizeHint);
                    Release(this.segment);
                    this.segment = longerSegment;
                }
            }

            return this.segment.AsMemory(this.segmentLength);
        }

        /// <inheritdoc/>
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            return this.GetMemory(sizeHint).Span;
        }

        /// <summary>
        /// Compresses what the segment holds into a frame and starts the segment over.
        /// </summary>
        /// <exception cref="InvalidOperationException">The document is longer than the format can record.</exception>
        public void CompressSegment()
        {
            if (this.segmentLength > Array.MaxLength - this.DocumentLength)
            {
                throw new InvalidOperationException("The manifest document exceeds the 2 GiB the archive format can record.");
            }

            var buffer = ArrayPool<byte>.Shared.Rent(compression.GetMaximumCompressedLength(this.segmentLength));

            try
            {
                var frameLength = compression.Compress(this.segment.AsSpan(0, this.segmentLength), buffer);
                this.Frames.Add(buffer[..frameLength]);
            }
            finally
            {
                Release(buffer);
            }

            this.DocumentLength += this.segmentLength;
            this.segmentLength = 0;
        }

        /// <summary>
        /// Zeroes the frames and releases the segment.
        /// </summary>
        public void Dispose()
        {
            Release(this.segment);

            foreach (var frame in this.Frames)
            {
                CryptographicOperations.ZeroMemory(frame);
            }
        }

        /// <summary>
        /// Zeroes a rented array and returns it to the pool.
        /// </summary>
        /// <param name="array">The rented array.</param>
        private static void Release(byte[] array)
        {
            CryptographicOperations.ZeroMemory(array);
            ArrayPool<byte>.Shared.Return(array);
        }
    }
}
