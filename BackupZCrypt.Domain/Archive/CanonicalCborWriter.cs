using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Writes the subset of CBOR (RFC 8949) the manifest document is made of, in the deterministic
/// encoding of RFC 8949 section 4.2.1: unsigned and negative integers, byte strings, UTF-8 text
/// strings, and arrays, each with the shortest argument that holds its value and a definite length,
/// and the simple value <c>null</c>.
/// </summary>
/// <remarks>
/// The writer keeps the encoded bytes in a buffer of its own so it can wipe them: every buffer it
/// outgrows is zeroed before it is dropped, and disposing of the writer zeroes the last one.
/// </remarks>
internal sealed class CanonicalCborWriter : IDisposable
{
    /// <summary>
    /// The additional information of the initial byte that encodes the simple value <c>null</c>.
    /// </summary>
    internal const int NullSimpleValue = 22;

    /// <summary>
    /// The largest argument held in the initial byte itself.
    /// </summary>
    internal const int LargestImmediateArgument = 23;

    /// <summary>
    /// The additional information announcing a one-byte argument.
    /// </summary>
    internal const int OneByteArgument = 24;

    /// <summary>
    /// The additional information announcing a two-byte argument.
    /// </summary>
    internal const int TwoByteArgument = 25;

    /// <summary>
    /// The additional information announcing a four-byte argument.
    /// </summary>
    internal const int FourByteArgument = 26;

    /// <summary>
    /// The additional information announcing an eight-byte argument.
    /// </summary>
    internal const int EightByteArgument = 27;

    /// <summary>
    /// The number of bits the major type is shifted by in the initial byte.
    /// </summary>
    internal const int MajorTypeShift = 5;

    /// <summary>
    /// The capacity of the first buffer.
    /// </summary>
    private const int InitialCapacity = 4096;

    /// <summary>
    /// The UTF-8 encoding text strings are written with, which refuses a string that is not valid
    /// Unicode instead of replacing what it cannot encode.
    /// </summary>
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );

    /// <summary>
    /// The buffer holding the bytes written so far at its start.
    /// </summary>
    private byte[] buffer = new byte[InitialCapacity];

    /// <summary>
    /// Gets the number of bytes written so far.
    /// </summary>
    public int Length { get; private set; }

    /// <summary>
    /// Gets the bytes written so far.
    /// </summary>
    public ReadOnlySpan<byte> WrittenSpan => this.buffer.AsSpan(0, this.Length);

    /// <summary>
    /// Writes an unsigned integer.
    /// </summary>
    /// <param name="value">The value.</param>
    public void WriteUInt64(ulong value)
    {
        this.WriteHead(CborMajorType.UnsignedInteger, value);
    }

    /// <summary>
    /// Writes a signed integer as an unsigned integer when it is not negative and as a negative
    /// integer otherwise.
    /// </summary>
    /// <param name="value">The value.</param>
    public void WriteInt64(long value)
    {
        if (value >= 0)
        {
            this.WriteHead(CborMajorType.UnsignedInteger, (ulong)value);
        }
        else
        {
            this.WriteHead(CborMajorType.NegativeInteger, (ulong)(-1 - value));
        }
    }

    /// <summary>
    /// Writes a byte string.
    /// </summary>
    /// <param name="value">The bytes.</param>
    public void WriteByteString(ReadOnlySpan<byte> value)
    {
        this.WriteHead(CborMajorType.ByteString, (ulong)value.Length);
        value.CopyTo(this.Reserve(value.Length));
    }

    /// <summary>
    /// Writes a text string as UTF-8.
    /// </summary>
    /// <param name="value">The text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="EncoderFallbackException"><paramref name="value"/> is not valid Unicode.</exception>
    public void WriteTextString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var length = StrictUtf8.GetByteCount(value);
        this.WriteHead(CborMajorType.TextString, (ulong)length);
        _ = StrictUtf8.GetBytes(value, this.Reserve(length));
    }

    /// <summary>
    /// Writes the head of an array, which the given number of data items written next belong to.
    /// </summary>
    /// <param name="count">The number of items in the array.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    public void WriteStartArray(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        this.WriteHead(CborMajorType.Array, (ulong)count);
    }

    /// <summary>
    /// Writes the simple value <c>null</c>.
    /// </summary>
    public void WriteNull()
    {
        this.WriteHead(CborMajorType.SimpleValue, NullSimpleValue);
    }

    /// <summary>
    /// Appends zero bytes after what was written until the output is the given length. The bytes are
    /// not a CBOR data item: they pad the output to a length that reveals less about it.
    /// </summary>
    /// <param name="length">The length of the padded output.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is shorter than what was written.</exception>
    public void PadWithZerosTo(int length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, this.Length);

        this.Reserve(length - this.Length).Clear();
    }

    /// <summary>
    /// Wipes the bytes written.
    /// </summary>
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(this.buffer);
        this.Length = 0;
    }

    /// <summary>
    /// Writes the initial byte of a data item and, unless the argument fits in it, the argument in the
    /// fewest of one, two, four, or eight big-endian bytes that hold it.
    /// </summary>
    /// <param name="majorType">The major type of the data item.</param>
    /// <param name="argument">The argument of the data item.</param>
    private void WriteHead(CborMajorType majorType, ulong argument)
    {
        var initialByte = (byte)((int)majorType << MajorTypeShift);

        if (argument <= LargestImmediateArgument)
        {
            this.Reserve(1)[0] = (byte)(initialByte | (byte)argument);
        }
        else if (argument <= byte.MaxValue)
        {
            var head = this.Reserve(2);
            head[0] = (byte)(initialByte | OneByteArgument);
            head[1] = (byte)argument;
        }
        else if (argument <= ushort.MaxValue)
        {
            var head = this.Reserve(3);
            head[0] = (byte)(initialByte | TwoByteArgument);
            BinaryPrimitives.WriteUInt16BigEndian(head[1..], (ushort)argument);
        }
        else if (argument <= uint.MaxValue)
        {
            var head = this.Reserve(5);
            head[0] = (byte)(initialByte | FourByteArgument);
            BinaryPrimitives.WriteUInt32BigEndian(head[1..], (uint)argument);
        }
        else
        {
            var head = this.Reserve(9);
            head[0] = (byte)(initialByte | EightByteArgument);
            BinaryPrimitives.WriteUInt64BigEndian(head[1..], argument);
        }
    }

    /// <summary>
    /// Extends the output by the given number of bytes, growing the buffer when it is too small, and
    /// returns the bytes added for the caller to fill.
    /// </summary>
    /// <param name="count">The number of bytes to add.</param>
    /// <returns>The bytes added.</returns>
    /// <exception cref="OverflowException">The output would exceed the largest array length.</exception>
    private Span<byte> Reserve(int count)
    {
        var required = checked(this.Length + count);

        if (required > this.buffer.Length)
        {
            this.Grow(required);
        }

        var reserved = this.buffer.AsSpan(this.Length, count);
        this.Length = required;
        return reserved;
    }

    /// <summary>
    /// Replaces the buffer with one at least twice as large that holds at least the given number of
    /// bytes, copying what was written and zeroing the buffer it replaces.
    /// </summary>
    /// <param name="required">The number of bytes the new buffer must hold.</param>
    private void Grow(int required)
    {
        var grown = new byte[Math.Max(required, (int)Math.Min(2L * this.buffer.Length, Array.MaxLength))];
        this.WrittenSpan.CopyTo(grown);
        CryptographicOperations.ZeroMemory(this.buffer);
        this.buffer = grown;
    }
}
