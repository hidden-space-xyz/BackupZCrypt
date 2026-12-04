using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The document a manifest encrypts: the compression mode of the archive, its file entries, and its
/// empty folders, written in deterministic CBOR with every pack and every chunk recorded once.
/// </summary>
/// <remarks>
/// <para>
/// The encryption algorithm, the key derivation function, and the master salt are recorded only in
/// the unencrypted preamble, which is bound into the ciphertext as associated data, so the document
/// holds nothing the preamble already does.
/// </para>
/// <para>
/// The document is a CBOR array of five items:
/// </para>
/// <list type="number">
/// <item><description>the compression mode, an integer;</description></item>
/// <item><description>the packs, an array of 16-byte byte strings holding each pack name;</description></item>
/// <item><description>
/// the chunks, an array of five-item arrays: the 32-byte SHA-256 hash of the chunk, its plaintext
/// size, the index of its pack in the packs, and its offset and length in that pack;
/// </description></item>
/// <item><description>
/// the files, an array of six-item arrays: the path, the size, the modification time in 100-nanosecond
/// ticks since the Unix epoch in UTC, the attributes or <c>null</c>, the Unix mode or <c>null</c>, and
/// an array with the index in the chunks of every chunk of the file, in order;
/// </description></item>
/// <item><description>the empty folders, an array of paths.</description></item>
/// </list>
/// <para>
/// Recording a chunk once makes two different locations for the same content impossible to express,
/// and every entry that references a chunk is read back as the same instance. A pack or a chunk listed
/// twice, or an index that names neither, is refused.
/// </para>
/// </remarks>
/// <param name="Compression">The compression mode applied to chunks.</param>
/// <param name="Files">The file entries, in the order they are written.</param>
/// <param name="Directories">The relative paths of the empty folders, in the order they are written.</param>
internal sealed record class ChunkManifestDocument(
    CompressionMode Compression,
    IReadOnlyList<ChunkManifestFileEntry> Files,
    IReadOnlyList<string> Directories
)
{
    /// <summary>
    /// The number of items in the document array.
    /// </summary>
    private const int DocumentItemCount = 5;

    /// <summary>
    /// The number of items in the array of a chunk.
    /// </summary>
    private const int ChunkItemCount = 5;

    /// <summary>
    /// The number of items in the array of a file entry.
    /// </summary>
    private const int FileItemCount = 6;

    /// <summary>
    /// The number of bytes a pack name is recorded in.
    /// </summary>
    private const int PackNameSize = 16;

    /// <summary>
    /// The number of characters in the Base64 form of a SHA-256 digest.
    /// </summary>
    private const int EncodedHashLength = 44;

    /// <summary>
    /// Writes the document, recording each pack and each chunk once, in the order the file entries
    /// first reference them.
    /// </summary>
    /// <param name="writer">The writer the document is written to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// A chunk hash is not the canonical Base64 form of a SHA-256 digest, a pack name is malformed, or
    /// one chunk is referenced at two different locations.
    /// </exception>
    internal void WriteTo(CanonicalCborWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        List<string> packs = [];
        Dictionary<string, int> packIndexes = new(StringComparer.Ordinal);
        List<ChunkManifestChunkRef> chunks = [];
        Dictionary<string, int> chunkIndexes = new(StringComparer.Ordinal);

        foreach (var chunk in this.Files.SelectMany(static file => file.Chunks))
        {
            if (chunkIndexes.TryGetValue(chunk.Hash, out var known))
            {
                if (chunks[known] != chunk)
                {
                    throw new ArgumentException("One chunk is referenced at two different locations.");
                }

                continue;
            }

            chunkIndexes.Add(chunk.Hash, chunks.Count);
            chunks.Add(chunk);

            if (packIndexes.TryAdd(chunk.Pack, packs.Count))
            {
                packs.Add(chunk.Pack);
            }
        }

        writer.WriteStartArray(DocumentItemCount);
        writer.WriteInt64((long)this.Compression);

        writer.WriteStartArray(packs.Count);
        foreach (var pack in packs)
        {
            WritePackName(writer, pack);
        }

        writer.WriteStartArray(chunks.Count);
        foreach (var chunk in chunks)
        {
            writer.WriteStartArray(ChunkItemCount);
            WriteHash(writer, chunk.Hash);
            writer.WriteInt64(chunk.Size);
            writer.WriteUInt64((ulong)packIndexes[chunk.Pack]);
            writer.WriteInt64(chunk.Offset);
            writer.WriteInt64(chunk.Length);
        }

        writer.WriteStartArray(this.Files.Count);
        foreach (var file in this.Files)
        {
            writer.WriteStartArray(FileItemCount);
            writer.WriteTextString(file.OriginalPath);
            writer.WriteInt64(file.TotalSize);
            writer.WriteInt64(file.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks);
            WriteOptional(writer, (int?)file.Attributes);
            WriteOptional(writer, file.UnixMode);
            writer.WriteStartArray(file.Chunks.Count);
            foreach (var chunk in file.Chunks)
            {
                writer.WriteUInt64((ulong)chunkIndexes[chunk.Hash]);
            }
        }

        writer.WriteStartArray(this.Directories.Count);
        foreach (var directory in this.Directories)
        {
            writer.WriteTextString(directory);
        }
    }

    /// <summary>
    /// Reads a document, resolving every chunk index of a file entry to the one chunk it names.
    /// </summary>
    /// <param name="reader">The reader positioned at the start of the document.</param>
    /// <returns>The document, with the modification times in UTC.</returns>
    /// <exception cref="InvalidDataException">
    /// The input is not a document of this layout in deterministic CBOR, lists a pack or a chunk
    /// twice, or holds an index that names no pack or chunk.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">A modification time is outside the range of <see cref="DateTime"/>.</exception>
    internal static ChunkManifestDocument ReadFrom(ref CanonicalCborReader reader)
    {
        ExpectArray(ref reader, DocumentItemCount);
        var compression = (CompressionMode)reader.ReadInt32();
        var packs = ReadPacks(ref reader);
        var chunks = ReadChunks(ref reader, packs);

        var files = new ChunkManifestFileEntry[reader.ReadStartArray()];
        for (var index = 0; index < files.Length; index++)
        {
            files[index] = ReadFile(ref reader, chunks);
        }

        var directories = new string[reader.ReadStartArray()];
        for (var index = 0; index < directories.Length; index++)
        {
            directories[index] = reader.ReadTextString();
        }

        return new ChunkManifestDocument(compression, files, directories);
    }

    /// <summary>
    /// Reads the packs, refusing a malformed or repeated pack name.
    /// </summary>
    /// <param name="reader">The reader positioned at the packs.</param>
    /// <returns>The pack names in their recorded order.</returns>
    /// <exception cref="InvalidDataException">A pack name is not 16 bytes long or is listed twice.</exception>
    private static string[] ReadPacks(ref CanonicalCborReader reader)
    {
        var packs = new string[reader.ReadStartArray()];
        HashSet<string> seen = new(packs.Length, StringComparer.Ordinal);

        for (var index = 0; index < packs.Length; index++)
        {
            var name = reader.ReadByteString();
            if (name.Length != PackNameSize)
            {
                throw new InvalidDataException("Manifest pack name has the wrong length.");
            }

            packs[index] = Convert.ToHexStringLower(name);
            if (!seen.Add(packs[index]))
            {
                throw new InvalidDataException("Manifest lists a pack twice.");
            }
        }

        return packs;
    }

    /// <summary>
    /// Reads the chunks, refusing a malformed or repeated hash and a pack index that names no pack.
    /// </summary>
    /// <param name="reader">The reader positioned at the chunks.</param>
    /// <param name="packs">The pack names the chunks index into.</param>
    /// <returns>The chunks in their recorded order.</returns>
    /// <exception cref="InvalidDataException">A chunk is malformed, listed twice, or names no pack.</exception>
    private static ChunkManifestChunkRef[] ReadChunks(ref CanonicalCborReader reader, string[] packs)
    {
        var chunks = new ChunkManifestChunkRef[reader.ReadStartArray()];
        HashSet<string> seen = new(chunks.Length, StringComparer.Ordinal);

        for (var index = 0; index < chunks.Length; index++)
        {
            ExpectArray(ref reader, ChunkItemCount);

            var hash = reader.ReadByteString();
            if (hash.Length != SHA256.HashSizeInBytes)
            {
                throw new InvalidDataException("Manifest chunk hash has the wrong length.");
            }

            var encodedHash = Convert.ToBase64String(hash);
            if (!seen.Add(encodedHash))
            {
                throw new InvalidDataException("Manifest lists a chunk twice.");
            }

            var size = reader.ReadInt32();
            var pack = packs[ReadIndex(ref reader, packs.Length)];
            chunks[index] = new ChunkManifestChunkRef(encodedHash, size, pack, reader.ReadInt32(), reader.ReadInt32());
        }

        return chunks;
    }

    /// <summary>
    /// Reads one file entry, resolving its chunk indexes.
    /// </summary>
    /// <param name="reader">The reader positioned at the file entry.</param>
    /// <param name="chunks">The chunks the entry indexes into.</param>
    /// <returns>The file entry.</returns>
    /// <exception cref="InvalidDataException">The entry is malformed or an index names no chunk.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The modification time is outside the range of <see cref="DateTime"/>.</exception>
    private static ChunkManifestFileEntry ReadFile(ref CanonicalCborReader reader, ChunkManifestChunkRef[] chunks)
    {
        ExpectArray(ref reader, FileItemCount);

        var path = reader.ReadTextString();
        var totalSize = reader.ReadInt64();
        var lastWriteTimeUtc = new DateTime(checked(DateTime.UnixEpoch.Ticks + reader.ReadInt64()), DateTimeKind.Utc);
        var attributes = (ManifestFileAttributes?)ReadOptionalInt32(ref reader);
        var unixMode = ReadOptionalInt32(ref reader);

        var fileChunks = new ChunkManifestChunkRef[reader.ReadStartArray()];
        for (var index = 0; index < fileChunks.Length; index++)
        {
            fileChunks[index] = chunks[ReadIndex(ref reader, chunks.Length)];
        }

        return new ChunkManifestFileEntry(path, totalSize, fileChunks, lastWriteTimeUtc, attributes, unixMode);
    }

    /// <summary>
    /// Reads the head of an array that must hold the given number of items.
    /// </summary>
    /// <param name="reader">The reader positioned at the array.</param>
    /// <param name="count">The number of items the array must hold.</param>
    /// <exception cref="InvalidDataException">The array holds another number of items.</exception>
    private static void ExpectArray(ref CanonicalCborReader reader, int count)
    {
        if (reader.ReadStartArray() != count)
        {
            throw new InvalidDataException("Manifest record has the wrong number of items.");
        }
    }

    /// <summary>
    /// Reads an index into a table of the given length.
    /// </summary>
    /// <param name="reader">The reader positioned at the index.</param>
    /// <param name="count">The length of the table.</param>
    /// <returns>The index.</returns>
    /// <exception cref="InvalidDataException">The index names no entry of the table.</exception>
    private static int ReadIndex(ref CanonicalCborReader reader, int count)
    {
        var index = reader.ReadUInt32();

        return index < (uint)count
            ? (int)index
            : throw new InvalidDataException("Manifest index names no recorded entry.");
    }

    /// <summary>
    /// Reads an integer that may be recorded as <c>null</c>.
    /// </summary>
    /// <param name="reader">The reader positioned at the value.</param>
    /// <returns>The integer, or <see langword="null"/>.</returns>
    private static int? ReadOptionalInt32(ref CanonicalCborReader reader)
    {
        return reader.TryReadNull() ? null : reader.ReadInt32();
    }

    /// <summary>
    /// Writes an integer that may be absent, as <c>null</c> when it is.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The integer, or <see langword="null"/>.</param>
    private static void WriteOptional(CanonicalCborWriter writer, int? value)
    {
        if (value is { } present)
        {
            writer.WriteInt64(present);
        }
        else
        {
            writer.WriteNull();
        }
    }

    /// <summary>
    /// Writes a pack name as the 16 bytes its hexadecimal form spells.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="pack">The pack name.</param>
    /// <exception cref="ArgumentException">The pack name is not of the form <see cref="BackupLayout.IsPackName"/> accepts.</exception>
    private static void WritePackName(CanonicalCborWriter writer, string pack)
    {
        if (!BackupLayout.IsPackName(pack))
        {
            throw new ArgumentException("Manifest chunk names a malformed pack.");
        }

        Span<byte> name = stackalloc byte[PackNameSize];
        _ = Convert.FromHexString(pack, name, out _, out _);
        writer.WriteByteString(name);
    }

    /// <summary>
    /// Writes a chunk hash as the 32 bytes of the SHA-256 digest its Base64 form spells.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="hash">The Base64 chunk hash.</param>
    /// <exception cref="ArgumentException">The hash is not the canonical Base64 form of a SHA-256 digest.</exception>
    private static void WriteHash(CanonicalCborWriter writer, string hash)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        Span<char> canonical = stackalloc char[EncodedHashLength];

        var decoded = Convert.TryFromBase64String(hash, digest, out var written)
            && written == SHA256.HashSizeInBytes;
        _ = Convert.TryToBase64Chars(digest, canonical, out _);

        if (!decoded || !canonical.SequenceEqual(hash))
        {
            throw new ArgumentException("Manifest chunk hash is not the canonical Base64 form of a SHA-256 digest.");
        }

        writer.WriteByteString(digest);
    }
}
