using System.Buffers.Binary;

using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Compression;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// Builds and reads the payload a manifest encrypts — the lengths of the document and of its
/// compressed frame, the frame, and the padding — so tests can craft a manifest around any document
/// or read the document a manifest holds.
/// </summary>
internal static class ManifestPayloads
{
    /// <summary>
    /// Builds the payload that holds a document, laid out as <see cref="ManifestCodec"/> lays it out.
    /// </summary>
    /// <param name="document">The serialized document.</param>
    /// <returns>The payload, ready to be encrypted.</returns>
    public static byte[] Wrap(byte[] document)
    {
        ZstdCompressionStrategy compression = new();
        var frame = new byte[compression.GetMaximumCompressedLength(document.Length)];
        var frameLength = compression.Compress(document, frame);
        var payload = new byte[LengthPadding.GetPaddedLength(ManifestCodec.PayloadHeaderSize + frameLength)];

        BinaryPrimitives.WriteInt32LittleEndian(payload, document.Length);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(sizeof(int)), frameLength);
        frame.AsSpan(0, frameLength).CopyTo(payload.AsSpan(ManifestCodec.PayloadHeaderSize));

        return payload;
    }

    /// <summary>
    /// Reads the document a decrypted payload holds.
    /// </summary>
    /// <param name="payload">The decrypted payload.</param>
    /// <returns>The serialized document.</returns>
    public static byte[] Unwrap(byte[] payload)
    {
        var document = new byte[BinaryPrimitives.ReadInt32LittleEndian(payload)];
        var frameLength = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(sizeof(int)));

        _ = new ZstdCompressionStrategy().Decompress(
            payload.AsSpan(ManifestCodec.PayloadHeaderSize, frameLength),
            document
        );

        return document;
    }
}
