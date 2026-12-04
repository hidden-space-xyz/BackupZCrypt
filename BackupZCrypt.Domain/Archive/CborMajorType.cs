namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The CBOR major types (RFC 8949, section 3.1) the manifest document is written with, held in the
/// top three bits of the initial byte of every data item.
/// </summary>
internal enum CborMajorType
{
    /// <summary>
    /// An unsigned integer, its value carried in the argument.
    /// </summary>
    UnsignedInteger = 0,

    /// <summary>
    /// A negative integer, minus one minus the argument.
    /// </summary>
    NegativeInteger = 1,

    /// <summary>
    /// A byte string, as many bytes as the argument counts.
    /// </summary>
    ByteString = 2,

    /// <summary>
    /// A UTF-8 text string, as many bytes as the argument counts.
    /// </summary>
    TextString = 3,

    /// <summary>
    /// An array, as many data items as the argument counts.
    /// </summary>
    Array = 4,

    /// <summary>
    /// A simple value, of which the manifest only writes <c>null</c>.
    /// </summary>
    SimpleValue = 7,
}
