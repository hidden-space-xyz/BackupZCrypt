using System.Buffers.Binary;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The keyed BLAKE2b-256 hash that identifies a chunk, held as its
/// <see cref="EncryptionConstants.ChunkHashSize"/> bytes.
/// </summary>
/// <remarks>
/// The manifest records a hash as canonical Base64 text; in memory it is a value of fixed size, so a
/// chunk reference holds no separate object for its hash, and hashes compare and key dictionaries
/// without being decoded. Only the canonical spelling of each hash is accepted, so one chunk can never
/// be recorded under two spellings.
/// </remarks>
public readonly struct ChunkHash : IEquatable<ChunkHash>
{
    /// <summary>
    /// The number of characters in the canonical Base64 form of a chunk hash.
    /// </summary>
    public const int Base64Length = 44;

    /// <summary>
    /// The first eight bytes of the hash, read as a little-endian integer.
    /// </summary>
    private readonly ulong first;

    /// <summary>
    /// The second eight bytes of the hash, read as a little-endian integer.
    /// </summary>
    private readonly ulong second;

    /// <summary>
    /// The third eight bytes of the hash, read as a little-endian integer.
    /// </summary>
    private readonly ulong third;

    /// <summary>
    /// The last eight bytes of the hash, read as a little-endian integer.
    /// </summary>
    private readonly ulong fourth;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChunkHash"/> struct from the bytes of a hash.
    /// </summary>
    /// <param name="bytes">Exactly <see cref="EncryptionConstants.ChunkHashSize"/> bytes.</param>
    private ChunkHash(ReadOnlySpan<byte> bytes)
    {
        this.first = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        this.second = BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]);
        this.third = BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]);
        this.fourth = BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]);
    }

    /// <summary>
    /// Determines whether two hashes are equal.
    /// </summary>
    /// <param name="left">The first hash.</param>
    /// <param name="right">The second hash.</param>
    /// <returns><see langword="true"/> when both hold the same bytes.</returns>
    public static bool operator ==(ChunkHash left, ChunkHash right)
    {
        return left.Equals(right);
    }

    /// <summary>
    /// Determines whether two hashes differ.
    /// </summary>
    /// <param name="left">The first hash.</param>
    /// <param name="right">The second hash.</param>
    /// <returns><see langword="true"/> when they hold different bytes.</returns>
    public static bool operator !=(ChunkHash left, ChunkHash right)
    {
        return !left.Equals(right);
    }

    /// <summary>
    /// Creates a hash from its bytes.
    /// </summary>
    /// <param name="bytes">The bytes of the hash.</param>
    /// <returns>The hash.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="bytes"/> is not exactly <see cref="EncryptionConstants.ChunkHashSize"/> bytes long.
    /// </exception>
    public static ChunkHash FromBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != EncryptionConstants.ChunkHashSize)
        {
            throw new ArgumentException("A chunk hash is exactly 32 bytes long.", nameof(bytes));
        }

        return new ChunkHash(bytes);
    }

    /// <summary>
    /// Reads a hash from its canonical Base64 form, refusing any other spelling of the same bytes.
    /// </summary>
    /// <param name="base64">The text to read.</param>
    /// <param name="hash">The hash, or the default value when the text is not the canonical form of one.</param>
    /// <returns>
    /// <see langword="true"/> when the text is the canonical Base64 of exactly
    /// <see cref="EncryptionConstants.ChunkHashSize"/> bytes.
    /// </returns>
    public static bool TryParse(ReadOnlySpan<char> base64, out ChunkHash hash)
    {
        hash = default;

        if (base64.Length != Base64Length)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[EncryptionConstants.ChunkHashSize];
        Span<char> canonical = stackalloc char[Base64Length];

        if (
            !Convert.TryFromBase64Chars(base64, bytes, out var written)
            || written != bytes.Length
            || !Convert.TryToBase64Chars(bytes, canonical, out _)
            || !canonical.SequenceEqual(base64)
        )
        {
            return false;
        }

        hash = new ChunkHash(bytes);
        return true;
    }

    /// <summary>
    /// Copies the bytes of the hash into a new array.
    /// </summary>
    /// <returns>The <see cref="EncryptionConstants.ChunkHashSize"/> bytes of the hash, which the caller owns.</returns>
    public byte[] ToArray()
    {
        var bytes = new byte[EncryptionConstants.ChunkHashSize];
        this.CopyTo(bytes);
        return bytes;
    }

    /// <summary>
    /// Writes the canonical Base64 form of the hash.
    /// </summary>
    /// <param name="destination">The buffer that receives the text.</param>
    /// <param name="charsWritten">The number of characters written, <see cref="Base64Length"/> on success.</param>
    /// <returns><see langword="true"/> when <paramref name="destination"/> has room for the text.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten)
    {
        Span<byte> bytes = stackalloc byte[EncryptionConstants.ChunkHashSize];
        this.CopyTo(bytes);

        return Convert.TryToBase64Chars(bytes, destination, out charsWritten);
    }

    /// <summary>
    /// Returns the canonical Base64 form of the hash, as the manifest records it.
    /// </summary>
    /// <returns>The Base64 text.</returns>
    public override string ToString()
    {
        Span<char> text = stackalloc char[Base64Length];
        _ = this.TryFormat(text, out _);
        return new string(text);
    }

    /// <summary>
    /// Determines whether this hash holds the same bytes as another.
    /// </summary>
    /// <param name="other">The hash to compare with.</param>
    /// <returns><see langword="true"/> when both hold the same bytes.</returns>
    public bool Equals(ChunkHash other)
    {
        return this.first == other.first
            && this.second == other.second
            && this.third == other.third
            && this.fourth == other.fourth;
    }

    /// <summary>
    /// Determines whether an object is a hash holding the same bytes as this one.
    /// </summary>
    /// <param name="obj">The object to compare with.</param>
    /// <returns><see langword="true"/> when <paramref name="obj"/> is an equal hash.</returns>
    public override bool Equals(object? obj)
    {
        return obj is ChunkHash other && this.Equals(other);
    }

    /// <summary>
    /// Returns a hash code for the hash.
    /// </summary>
    /// <returns>A hash code combining every byte of the hash.</returns>
    public override int GetHashCode()
    {
        return HashCode.Combine(this.first, this.second, this.third, this.fourth);
    }

    /// <summary>
    /// Writes the bytes of the hash.
    /// </summary>
    /// <param name="destination">At least <see cref="EncryptionConstants.ChunkHashSize"/> bytes.</param>
    private void CopyTo(Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(destination, this.first);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], this.second);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[16..], this.third);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[24..], this.fourth);
    }
}
