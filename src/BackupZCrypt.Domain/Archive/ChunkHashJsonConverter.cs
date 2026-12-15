using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Reads and writes a <see cref="ChunkHash"/> as the canonical Base64 string the manifest records,
/// without allocating a string for it.
/// </summary>
/// <remarks>
/// A value that is not a string, or not the canonical Base64 of a chunk hash, fails deserialization,
/// so a manifest that records one is refused as malformed. The text is written through the writer's
/// encoder, escaped exactly as a string of the same characters would be.
/// </remarks>
internal sealed class ChunkHashJsonConverter : JsonConverter<ChunkHash>
{
    /// <summary>
    /// The longest a JSON string can be and still unescape to <see cref="ChunkHash.Base64Length"/>
    /// characters: an escape sequence spells one character with at most six bytes.
    /// </summary>
    private const int MaximumEscapedLength = 6 * ChunkHash.Base64Length;

    /// <summary>
    /// Reads a hash from a JSON string.
    /// </summary>
    /// <param name="reader">The reader, positioned on the value.</param>
    /// <param name="typeToConvert">The type to convert, <see cref="ChunkHash"/>.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The hash.</returns>
    /// <exception cref="JsonException">The value is not a string holding the canonical Base64 of a chunk hash.</exception>
    public override ChunkHash Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is not JsonTokenType.String)
        {
            throw new JsonException("A chunk hash is recorded as a string.");
        }

        var length = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;

        if (length > MaximumEscapedLength)
        {
            throw new JsonException("A chunk hash is not canonical Base64 of 32 bytes.");
        }

        Span<char> text = stackalloc char[MaximumEscapedLength];
        var written = reader.CopyString(text);

        return ChunkHash.TryParse(text[..written], out var hash)
            ? hash
            : throw new JsonException("A chunk hash is not canonical Base64 of 32 bytes.");
    }

    /// <summary>
    /// Writes a hash as a JSON string.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The hash to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public override void Write(Utf8JsonWriter writer, ChunkHash value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        Span<char> text = stackalloc char[ChunkHash.Base64Length];
        _ = value.TryFormat(text, out var written);
        writer.WriteStringValue(text[..written]);
    }
}
