namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Computes the keyed hash that identifies a chunk: it keys deduplication, is the associated data
/// the chunk is sealed with, and is checked again when the chunk is read back.
/// </summary>
/// <remarks>
/// The hash is keyed with a sub-key of the archive, so only someone who knows the password can work
/// out the hash of a given chunk: a manifest read without the password's keys cannot be matched
/// against the chunks of known files. An archive records no hash identifier, so a single strategy
/// computes the hash of every chunk ever written.
/// </remarks>
public interface IChunkHashStrategy
{
    /// <summary>
    /// Expands the hash key from a master key with HKDF-Expand over SHA-256 (RFC 5869), straight into
    /// memory the strategy manages, so the key's bytes never reach the caller.
    /// </summary>
    /// <param name="masterKey">The pseudorandom key to expand, at least 32 bytes long, which stays owned by the caller.</param>
    /// <param name="context">The label binding the key to its purpose.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    /// <exception cref="ArgumentException"><paramref name="masterKey"/> is shorter than 32 bytes.</exception>
    public IChunkHashKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context);

    /// <summary>
    /// Computes the keyed hash of a chunk straight into a buffer the caller owns.
    /// </summary>
    /// <param name="chunk">The plaintext of the chunk.</param>
    /// <param name="key">The hash key, created by this strategy.</param>
    /// <param name="destination">
    /// The buffer that receives the hash: exactly 32 bytes long.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> does not have the hash's length, or <paramref name="key"/> was
    /// not created by this strategy.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><paramref name="key"/> has been disposed of.</exception>
    public void ComputeHash(ReadOnlySpan<byte> chunk, IChunkHashKey key, Span<byte> destination);
}
