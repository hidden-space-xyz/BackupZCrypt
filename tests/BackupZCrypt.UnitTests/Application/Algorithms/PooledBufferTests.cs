using System.Runtime.InteropServices;

using BackupZCrypt.Application.Algorithms;

namespace BackupZCrypt.UnitTests.Application.Algorithms;

/// <summary>
/// Tests for <see cref="PooledBuffer"/>.
/// </summary>
public sealed class PooledBufferTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1000)]
    internal void RentExposesExactlyTheRequestedLength(int length)
    {
        using var buffer = PooledBuffer.Rent(length);

        Assert.Equal(length, buffer.Length);
        Assert.Equal(length, buffer.Memory.Length);
        Assert.Equal(length, buffer.Span.Length);
    }

    [Fact]
    internal void RentRejectsANegativeLength()
    {
        Assert.Equal("length", Assert.Throws<ArgumentOutOfRangeException>(() => PooledBuffer.Rent(-1)).ParamName);
    }

    [Fact]
    internal void CopyOfHoldsACopyOfTheSource()
    {
        byte[] source = [1, 2, 3, 4, 5];

        using var buffer = PooledBuffer.CopyOf(source);
        source[0] = 99;

        Assert.Equal([1, 2, 3, 4, 5], buffer.Span.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(10)]
    internal void ShrinkKeepsTheLeadingBytes(int length)
    {
        using var buffer = PooledBuffer.CopyOf([0, 1, 2, 3, 4, 5, 6, 7, 8, 9]);

        buffer.Shrink(length);

        Assert.Equal(length, buffer.Length);
        Assert.Equal(Enumerable.Range(0, length).Select(static value => (byte)value), buffer.Span.ToArray());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    internal void ShrinkRejectsALengthOutsideTheBuffer(int length)
    {
        using var buffer = PooledBuffer.Rent(10);

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Shrink(length));
        Assert.Equal(10, buffer.Length);
    }

    [Fact]
    internal void ShrinkCannotGrowTheBufferBackAfterShrinking()
    {
        using var buffer = PooledBuffer.Rent(10);
        buffer.Shrink(4);

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Shrink(5));
    }

    [Fact]
    internal void DisposedBufferRefusesEveryAccess()
    {
        var buffer = PooledBuffer.Rent(8);
        buffer.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => buffer.Memory);
        _ = Assert.Throws<ObjectDisposedException>(() => buffer.Span.Length);
        _ = Assert.Throws<ObjectDisposedException>(() => buffer.Shrink(1));
    }

    [Fact]
    internal void DisposeWipesEveryRentedByteEvenAfterShrinking()
    {
        var buffer = PooledBuffer.Rent(100);
        var array = ArrayOf(buffer);
        buffer.Span.Fill(0xAB);
        buffer.Shrink(10);

        buffer.Dispose();

        Assert.All(array.Take(100), static value => Assert.Equal(0, value));
    }

    [Fact]
    internal void DisposingTwiceNeverTouchesTheArrayAgain()
    {
        const int length = 3 * 1000;
        var buffer = PooledBuffer.Rent(length);
        var array = ArrayOf(buffer);
        buffer.Dispose();
        array.AsSpan(0, length).Fill(0x5A);

        buffer.Dispose();

        Assert.All(array.Take(length), static value => Assert.Equal(0x5A, value));
    }

    private static byte[] ArrayOf(PooledBuffer buffer)
    {
        Assert.True(MemoryMarshal.TryGetArray<byte>(buffer.Memory, out var segment));
        return segment.Array!;
    }
}
