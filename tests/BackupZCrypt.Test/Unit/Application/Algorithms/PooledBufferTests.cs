using System.Runtime.InteropServices;

using BackupZCrypt.Application.Algorithms;

namespace BackupZCrypt.Test.Unit.Application.Algorithms;

/// <summary>
/// Unit tests for <see cref="PooledBuffer"/>, the pooled buffer every chunk, compressed form, sealed
/// form, and decrypted plaintext passes through, which must expose exactly the bytes it was rented
/// for and wipe every one of them before the array goes back to the pool.
/// </summary>
public sealed class PooledBufferTests
{
    [Fact]
    internal void Rent_ExposesExactlyTheRequestedLength()
    {
        using var buffer = PooledBuffer.Rent(3000);

        Assert.Multiple(
            () => Assert.Equal(3000, buffer.Length),
            () => Assert.Equal(3000, buffer.Memory.Length),
            () => Assert.Equal(3000, buffer.Span.Length)
        );
    }

    [Fact]
    internal void Rent_NegativeLength_IsRefused()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => PooledBuffer.Rent(-1));
    }

    [Fact]
    internal void CopyOf_HoldsACopyOfTheSource()
    {
        byte[] source = [1, 2, 3, 4, 5];

        using var buffer = PooledBuffer.CopyOf(source);
        source[0] = 9;

        Assert.Equal([1, 2, 3, 4, 5], buffer.Span.ToArray());
    }

    [Fact]
    internal void Dispose_WipesEveryByteTheBufferWasRentedWithEvenAfterItShrank()
    {
        var buffer = PooledBuffer.Rent(3001);
        Assert.True(MemoryMarshal.TryGetArray<byte>(buffer.Memory, out var segment));
        buffer.Span.Fill(0xAB);
        buffer.Shrink(10);

        buffer.Dispose();

        Assert.All(segment.Array!.AsSpan(0, 3001).ToArray(), static b => Assert.Equal(0, b));
    }

    [Fact]
    internal void Dispose_Twice_DoesNothingTheSecondTime()
    {
        var buffer = PooledBuffer.Rent(16);

        buffer.Dispose();
        var exception = Record.Exception(buffer.Dispose);

        Assert.Null(exception);
    }

    [Fact]
    internal void Members_AfterDisposal_AreRefused()
    {
        var buffer = PooledBuffer.Rent(16);
        buffer.Dispose();

        Assert.Multiple(
            () => Assert.Throws<ObjectDisposedException>(() => buffer.Memory),
            () => Assert.Throws<ObjectDisposedException>(() => buffer.Span.Length),
            () => Assert.Throws<ObjectDisposedException>(() => buffer.Shrink(1))
        );
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(17)]
    internal void Shrink_ToALengthOutsideTheBuffer_IsRefused(int length)
    {
        using var buffer = PooledBuffer.Rent(16);

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Shrink(length));
    }

    [Fact]
    internal void Shrink_ExposesOnlyTheKeptBytes()
    {
        using var buffer = PooledBuffer.CopyOf([1, 2, 3, 4]);

        buffer.Shrink(2);

        Assert.Equal([1, 2], buffer.Memory.ToArray());
    }
}
