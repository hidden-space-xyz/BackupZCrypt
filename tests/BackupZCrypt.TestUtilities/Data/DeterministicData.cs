using System.Text;

namespace BackupZCrypt.TestUtilities.Data;

/// <summary>
/// Generates test content that is identical on every run for the same seed.
/// </summary>
public static class DeterministicData
{
    private static readonly string[] Words =
    [
        "backup", "archive", "chunk", "manifest", "cipher", "nonce", "restore", "verify",
        "folder", "stream", "header", "padding", "budget", "parallel", "update", "compress",
    ];

    /// <summary>
    /// Returns pseudo-random bytes, which compression cannot shrink.
    /// </summary>
    /// <param name="length">The number of bytes.</param>
    /// <param name="seed">The seed that fixes the content.</param>
    /// <returns>The bytes.</returns>
    public static byte[] RandomBytes(int length, int seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>
    /// Returns UTF-8 text built from a small vocabulary, which compresses well but is not a single
    /// repeated pattern.
    /// </summary>
    /// <param name="length">The number of bytes.</param>
    /// <param name="seed">The seed that fixes the content.</param>
    /// <returns>The bytes.</returns>
    public static byte[] CompressibleBytes(int length, int seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        var random = new Random(seed);
        var builder = new StringBuilder(length + 16);

        while (builder.Length < length)
        {
            _ = builder.Append(Words[random.Next(Words.Length)]).Append(random.Next(8) == 0 ? '\n' : ' ');
        }

        return Encoding.UTF8.GetBytes(builder.ToString(0, length));
    }
}
