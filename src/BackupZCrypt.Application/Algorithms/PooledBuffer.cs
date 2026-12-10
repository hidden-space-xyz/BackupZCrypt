using System.Buffers;
using System.Security.Cryptography;

namespace BackupZCrypt.Application.Algorithms;

/// <summary>
/// A buffer of an exact length rented from the shared array pool, wiped before it goes back to the
/// pool, which is how chunks, their compressed and sealed forms, and their decrypted plaintext pass
/// between the chunker, the sealer, and the pack reader and writer.
/// </summary>
/// <remarks>
/// Renting instead of allocating keeps the large object heap, and the full garbage collections it
/// triggers, out of the per-chunk path. Every byte the buffer may have been given is zeroed when it is
/// disposed, so no plaintext, compressed form, or key-dependent byte survives in a pooled array that
/// other code rents later.
/// </remarks>
public sealed class PooledBuffer : IMemoryOwner<byte>
{
    /// <summary>
    /// The number of bytes the buffer was rented with, all of which are wiped on disposal.
    /// </summary>
    private readonly int capacity;

    /// <summary>
    /// The rented array, or <see langword="null"/> once the buffer has been disposed of.
    /// </summary>
    private byte[]? array;

    /// <summary>
    /// Initializes a new instance of the <see cref="PooledBuffer"/> class.
    /// </summary>
    /// <param name="array">The rented array.</param>
    /// <param name="length">The number of bytes of <paramref name="array"/> the buffer exposes.</param>
    private PooledBuffer(byte[] array, int length)
    {
        this.array = array;
        this.capacity = length;
        this.Length = length;
    }

    /// <summary>
    /// Gets the number of bytes the buffer exposes.
    /// </summary>
    public int Length { get; private set; }

    /// <summary>
    /// Gets the bytes the buffer exposes.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed of.</exception>
    public Memory<byte> Memory => this.Array.AsMemory(0, this.Length);

    /// <summary>
    /// Gets the bytes the buffer exposes as a span.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed of.</exception>
    public Span<byte> Span => this.Array.AsSpan(0, this.Length);

    /// <summary>
    /// Gets the rented array.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed of.</exception>
    private byte[] Array => this.array ?? throw new ObjectDisposedException(nameof(PooledBuffer));

    /// <summary>
    /// Rents a buffer of exactly <paramref name="length"/> bytes. Its contents are unspecified until
    /// written.
    /// </summary>
    /// <param name="length">The number of bytes the buffer exposes.</param>
    /// <returns>The buffer, which the caller owns and must dispose of.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
    public static PooledBuffer Rent(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        return new PooledBuffer(ArrayPool<byte>.Shared.Rent(length), length);
    }

    /// <summary>
    /// Rents a buffer holding a copy of <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The bytes to copy.</param>
    /// <returns>The buffer, which the caller owns and must dispose of.</returns>
    public static PooledBuffer CopyOf(ReadOnlySpan<byte> source)
    {
        var buffer = Rent(source.Length);
        source.CopyTo(buffer.Span);
        return buffer;
    }

    /// <summary>
    /// Shortens the bytes the buffer exposes to its first <paramref name="length"/> bytes, as when
    /// fewer bytes were written into it than it was rented for. Every byte it was rented with is
    /// still wiped on disposal.
    /// </summary>
    /// <param name="length">The number of bytes the buffer keeps exposing.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is negative or longer than the buffer.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed of.</exception>
    public void Shrink(int length)
    {
        ObjectDisposedException.ThrowIf(this.array is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, this.Length);

        this.Length = length;
    }

    /// <summary>
    /// Zeroes every byte the buffer was rented with and returns the array to the pool. Disposing of
    /// the buffer again does nothing.
    /// </summary>
    public void Dispose()
    {
        var rented = Interlocked.Exchange(ref this.array, null);

        if (rented is null)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(rented.AsSpan(0, this.capacity));
        ArrayPool<byte>.Shared.Return(rented);
    }
}
