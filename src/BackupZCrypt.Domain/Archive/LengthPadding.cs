using System.Numerics;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The length a pack file, and the encrypted document of a manifest, is padded to before it is
/// written, so its size reveals only roughly how much it holds.
/// </summary>
/// <remarks>
/// The rule is Padmé, from Nikitin et al., "Reducing Metadata Leakage from Encrypted Files and
/// Communication with PURBs" (PETS 2019): a length is rounded up so that only the most significant
/// bits of its binary form remain free, which leaks <c>O(log log n)</c> bits about it at an overhead
/// of at most about 12% for a tiny pack and about 3% for a pack of 8 MiB or more. Padding a length
/// that is already a power of two leaves it unchanged, so a pack never grows past
/// <see cref="BackupConstants.MaximumPackSize"/>.
/// </remarks>
public static class LengthPadding
{
    /// <summary>
    /// Returns the length content of the given length is padded to.
    /// </summary>
    /// <param name="length">The number of bytes of content: the stored chunks of a pack, or the compressed document of a manifest.</param>
    /// <returns>The padded length, never smaller than <paramref name="length"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is not positive.</exception>
    public static int GetPaddedLength(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);

        var exponent = BitOperations.Log2((uint)length);
        var exponentBits = BitOperations.Log2((uint)exponent) + 1;
        var freeBits = Math.Max(exponent - exponentBits, 0);
        var mask = (1L << freeBits) - 1;

        return checked((int)((length + mask) & ~mask));
    }
}
