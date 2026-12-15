using System.Text.Json.Serialization;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// References a stored chunk within a manifest file entry, where in which pack it is stored, and
/// whether it is stored compressed.
/// </summary>
/// <remarks>
/// The chunk's nonce is not recorded here: the stored chunk carries it in front of its ciphertext.
/// Every reference to the same chunk records the same location and the same compression, so one
/// chunk is stored once.
/// </remarks>
/// <param name="Hash">
/// The keyed BLAKE2b-256 hash of the chunk's plaintext, under the archive's chunk hash sub-key, which
/// the manifest records as canonical Base64. It keys deduplication, is the associated data the stored
/// chunk is authenticated under, and is what the plaintext is checked against when the chunk is read
/// back.
/// </param>
/// <param name="Size">The plaintext length of the chunk in bytes.</param>
/// <param name="Pack">The name of the pack file the stored chunk is written in.</param>
/// <param name="Offset">The position of the stored chunk within its pack, in bytes.</param>
/// <param name="Length">The length of the stored chunk: its nonce, ciphertext, and tag.</param>
/// <param name="Compressed">
/// Whether the sealed content is a Zstandard frame of the plaintext rather than the plaintext itself;
/// omitted from the manifest when it is not.
/// </param>
public sealed record class ChunkManifestChunkRef(
    [property: JsonConverter(typeof(ChunkHashJsonConverter))] ChunkHash Hash,
    int Size,
    string Pack,
    int Offset,
    int Length,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Compressed = false
);
