using System.Buffers.Binary;
using System.Text;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Reads the subset of CBOR (RFC 8949) <see cref="CanonicalCborWriter"/> writes, and only in its
/// deterministic encoding, so every value has exactly one accepted form.
/// </summary>
/// <remarks>
/// A data item is refused when its argument is longer than its value needs, when its length is
/// indefinite or reaches beyond the input, when its major type or simple value is not the one asked
/// for, or when a text string is not valid UTF-8. An array cannot announce more items than bytes
/// remain, so no count read from the input can make a caller allocate more than the input could fill.
/// </remarks>
internal ref struct CanonicalCborReader
{
    /// <summary>
    /// The UTF-8 encoding text strings are read with, which refuses invalid bytes instead of replacing
    /// them.
    /// </summary>
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );

    /// <summary>
    /// The input being read.
    /// </summary>
    private readonly ReadOnlySpan<byte> data;

    /// <summary>
    /// Initializes a new instance of the <see cref="CanonicalCborReader"/> struct at the start of the
    /// given input.
    /// </summary>
    /// <param name="data">The input to read.</param>
    public CanonicalCborReader(ReadOnlySpan<byte> data)
    {
        this.data = data;
    }

    /// <summary>
    /// Gets the number of bytes read so far.
    /// </summary>
    public int BytesConsumed { get; private set; }

    /// <summary>
    /// Gets the number of bytes not read yet.
    /// </summary>
    private readonly int BytesRemaining => this.data.Length - this.BytesConsumed;

    /// <summary>
    /// Reads an unsigned integer that fits in 32 bits.
    /// </summary>
    /// <returns>The value.</returns>
    /// <exception cref="InvalidDataException">The next data item is not such an integer in deterministic encoding.</exception>
    public uint ReadUInt32()
    {
        var value = this.ReadHead(CborMajorType.UnsignedInteger);

        return value <= uint.MaxValue
            ? (uint)value
            : throw new InvalidDataException("CBOR integer is out of range.");
    }

    /// <summary>
    /// Reads an unsigned or negative integer that fits in 32 bits.
    /// </summary>
    /// <returns>The value.</returns>
    /// <exception cref="InvalidDataException">The next data item is not such an integer in deterministic encoding.</exception>
    public int ReadInt32()
    {
        var value = this.ReadInt64();

        return value is >= int.MinValue and <= int.MaxValue
            ? (int)value
            : throw new InvalidDataException("CBOR integer is out of range.");
    }

    /// <summary>
    /// Reads an unsigned or negative integer that fits in 64 signed bits.
    /// </summary>
    /// <returns>The value.</returns>
    /// <exception cref="InvalidDataException">The next data item is not such an integer in deterministic encoding.</exception>
    public long ReadInt64()
    {
        var (majorType, argument) = this.ReadAnyHead();

        if (argument > long.MaxValue)
        {
            throw new InvalidDataException("CBOR integer is out of range.");
        }

        return majorType switch
        {
            CborMajorType.UnsignedInteger => (long)argument,
            CborMajorType.NegativeInteger => -1 - (long)argument,
            _ => throw new InvalidDataException("CBOR data item is not an integer."),
        };
    }

    /// <summary>
    /// Reads a byte string.
    /// </summary>
    /// <returns>The bytes, a slice of the input.</returns>
    /// <exception cref="InvalidDataException">The next data item is not a byte string in deterministic encoding.</exception>
    public ReadOnlySpan<byte> ReadByteString()
    {
        return this.Take(this.ReadLength(CborMajorType.ByteString));
    }

    /// <summary>
    /// Reads a text string.
    /// </summary>
    /// <returns>The text.</returns>
    /// <exception cref="InvalidDataException">
    /// The next data item is not a text string in deterministic encoding, or its bytes are not valid UTF-8.
    /// </exception>
    public string ReadTextString()
    {
        var bytes = this.Take(this.ReadLength(CborMajorType.TextString));

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("CBOR text string is not valid UTF-8.", exception);
        }
    }

    /// <summary>
    /// Reads the head of an array, whose items are the data items read next.
    /// </summary>
    /// <returns>The number of items in the array.</returns>
    /// <exception cref="InvalidDataException">
    /// The next data item is not an array in deterministic encoding, or it announces more items than
    /// bytes remain.
    /// </exception>
    public int ReadStartArray()
    {
        return this.ReadLength(CborMajorType.Array);
    }

    /// <summary>
    /// Reads the simple value <c>null</c> when it is the next data item, and reads nothing otherwise.
    /// </summary>
    /// <returns><see langword="true"/> when <c>null</c> was read.</returns>
    public bool TryReadNull()
    {
        const byte NullInitialByte =
            ((int)CborMajorType.SimpleValue << CanonicalCborWriter.MajorTypeShift) | CanonicalCborWriter.NullSimpleValue;

        if (this.BytesRemaining > 0 && this.data[this.BytesConsumed] == NullInitialByte)
        {
            this.BytesConsumed++;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads the head of a data item of the given major type whose argument is a length, checking that
    /// the length does not reach beyond the input.
    /// </summary>
    /// <param name="majorType">The major type the data item must have.</param>
    /// <returns>The length.</returns>
    /// <exception cref="InvalidDataException">
    /// The data item has another major type, is not in deterministic encoding, or its length exceeds
    /// the bytes that remain.
    /// </exception>
    private int ReadLength(CborMajorType majorType)
    {
        var length = this.ReadHead(majorType);

        return length <= (ulong)this.BytesRemaining
            ? (int)length
            : throw new InvalidDataException("CBOR length reaches beyond the end of the input.");
    }

    /// <summary>
    /// Reads the head of a data item of the given major type.
    /// </summary>
    /// <param name="majorType">The major type the data item must have.</param>
    /// <returns>The argument.</returns>
    /// <exception cref="InvalidDataException">The data item has another major type or is not in deterministic encoding.</exception>
    private ulong ReadHead(CborMajorType majorType)
    {
        var (actual, argument) = this.ReadAnyHead();

        return actual == majorType
            ? argument
            : throw new InvalidDataException("CBOR data item has an unexpected major type.");
    }

    /// <summary>
    /// Reads the initial byte of a data item and its argument, refusing an argument held in more bytes
    /// than its value needs and the additional information values the deterministic encoding never uses.
    /// </summary>
    /// <returns>The major type and the argument.</returns>
    /// <exception cref="InvalidDataException">The input ends, or the head is not in deterministic encoding.</exception>
    private (CborMajorType MajorType, ulong Argument) ReadAnyHead()
    {
        var initialByte = this.Take(1)[0];
        var majorType = (CborMajorType)(initialByte >> CanonicalCborWriter.MajorTypeShift);
        var additionalInformation = initialByte & 0x1F;

        var (argument, smallestAllowed) = additionalInformation switch
        {
            <= CanonicalCborWriter.LargestImmediateArgument => ((ulong)additionalInformation, 0UL),
            CanonicalCborWriter.OneByteArgument => (this.Take(1)[0], CanonicalCborWriter.LargestImmediateArgument + 1UL),
            CanonicalCborWriter.TwoByteArgument => (BinaryPrimitives.ReadUInt16BigEndian(this.Take(2)), byte.MaxValue + 1UL),
            CanonicalCborWriter.FourByteArgument => (BinaryPrimitives.ReadUInt32BigEndian(this.Take(4)), ushort.MaxValue + 1UL),
            CanonicalCborWriter.EightByteArgument => (BinaryPrimitives.ReadUInt64BigEndian(this.Take(8)), uint.MaxValue + 1UL),
            _ => throw new InvalidDataException("CBOR data item has an indefinite length or a reserved encoding."),
        };

        return argument >= smallestAllowed
            ? (majorType, argument)
            : throw new InvalidDataException("CBOR argument is not in its shortest form.");
    }

    /// <summary>
    /// Reads the given number of bytes.
    /// </summary>
    /// <param name="count">The number of bytes to read.</param>
    /// <returns>The bytes, a slice of the input.</returns>
    /// <exception cref="InvalidDataException">Fewer bytes remain.</exception>
    private ReadOnlySpan<byte> Take(int count)
    {
        if (count > this.BytesRemaining)
        {
            throw new InvalidDataException("CBOR input ends in the middle of a data item.");
        }

        var taken = this.data.Slice(this.BytesConsumed, count);
        this.BytesConsumed += count;
        return taken;
    }
}
