using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace BackupZCrypt.UnitTests.Infrastructure.Support;

/// <summary>
/// A straightforward managed implementation of scrypt exactly as RFC 7914 specifies it, independent of
/// libsodium, to check that an archive's master key can be reproduced by any implementation.
/// </summary>
internal static class ScryptReference
{
    internal static byte[] Derive(byte[] password, byte[] salt, int cost, int blockSize, int parallelization, int length)
    {
        var blockLength = 128 * blockSize;
        var blocks = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, parallelization * blockLength);

        for (var i = 0; i < parallelization; i++)
        {
            RoMix(blocks.AsSpan(i * blockLength, blockLength), cost, blockSize);
        }

        return Rfc2898DeriveBytes.Pbkdf2(password, blocks, 1, HashAlgorithmName.SHA256, length);
    }

    private static void RoMix(Span<byte> block, int cost, int blockSize)
    {
        var words = 32 * blockSize;
        var x = new uint[words];
        var scratch = new uint[words];
        var v = new uint[cost * words];

        for (var i = 0; i < words; i++)
        {
            x[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(4 * i)..]);
        }

        for (var i = 0; i < cost; i++)
        {
            x.CopyTo(v, i * words);
            BlockMix(x, scratch, blockSize);
        }

        for (var i = 0; i < cost; i++)
        {
            var j = (int)(x[((2 * blockSize) - 1) * 16] & (uint)(cost - 1));

            for (var k = 0; k < words; k++)
            {
                x[k] ^= v[(j * words) + k];
            }

            BlockMix(x, scratch, blockSize);
        }

        for (var i = 0; i < words; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(block[(4 * i)..], x[i]);
        }
    }

    private static void BlockMix(uint[] block, uint[] scratch, int blockSize)
    {
        Span<uint> x = stackalloc uint[16];
        block.AsSpan(((2 * blockSize) - 1) * 16, 16).CopyTo(x);

        for (var i = 0; i < 2 * blockSize; i++)
        {
            for (var k = 0; k < 16; k++)
            {
                x[k] ^= block[(i * 16) + k];
            }

            Salsa20Core8(x);
            x.CopyTo(scratch.AsSpan(i * 16, 16));
        }

        for (var i = 0; i < blockSize; i++)
        {
            scratch.AsSpan(2 * i * 16, 16).CopyTo(block.AsSpan(i * 16, 16));
            scratch.AsSpan(((2 * i) + 1) * 16, 16).CopyTo(block.AsSpan((blockSize + i) * 16, 16));
        }
    }

    private static void Salsa20Core8(Span<uint> state)
    {
        Span<uint> x = stackalloc uint[16];
        state.CopyTo(x);

        for (var round = 0; round < 8; round += 2)
        {
            QuarterRound(x, 0, 4, 8, 12);
            QuarterRound(x, 5, 9, 13, 1);
            QuarterRound(x, 10, 14, 2, 6);
            QuarterRound(x, 15, 3, 7, 11);
            QuarterRound(x, 0, 1, 2, 3);
            QuarterRound(x, 5, 6, 7, 4);
            QuarterRound(x, 10, 11, 8, 9);
            QuarterRound(x, 15, 12, 13, 14);
        }

        for (var i = 0; i < 16; i++)
        {
            state[i] += x[i];
        }
    }

    private static void QuarterRound(Span<uint> x, int a, int b, int c, int d)
    {
        x[b] ^= BitOperations.RotateLeft(x[a] + x[d], 7);
        x[c] ^= BitOperations.RotateLeft(x[b] + x[a], 9);
        x[d] ^= BitOperations.RotateLeft(x[c] + x[b], 13);
        x[a] ^= BitOperations.RotateLeft(x[d] + x[c], 18);
    }
}
