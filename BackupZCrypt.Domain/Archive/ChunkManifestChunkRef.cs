namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// References a stored chunk within a manifest file entry.
/// </summary>
/// <remarks>
/// The chunk's nonce is not recorded here: the stored chunk carries it in front of its ciphertext.
/// </remarks>
/// <param name="Hash">
/// The Base64-encoded SHA-256 hash of the chunk's plaintext. It keys deduplication, is the associated
/// data the stored chunk is authenticated under, and is the input to the keyed HMAC that produces the
/// chunk's on-disk file name; it is never the file name itself.
/// </param>
/// <param name="Size">The plaintext length of the chunk in bytes.</param>
public sealed record class ChunkManifestChunkRef(string Hash, int Size);
