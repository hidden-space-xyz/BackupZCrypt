using System.Collections.Frozen;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Decides, from an archive's <see cref="CompressionMode"/>, how the chunks of each file are sealed.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CompressionMode.Selective"/> spends compression only where it pays off. A file whose
/// extension names a format that is already compressed, such as a photo, a video, a song, an archive,
/// or an Office document, is stored as it is without being tried, which saves the time compressing it
/// would take for next to no gain. Every other chunk is compressed and kept compressed only when that
/// makes it at least a sixteenth smaller, so content that hardly shrinks, whatever its name, is stored
/// as it is and costs nothing to decompress on restore.
/// </para>
/// <para>
/// None of this is part of the archive format: each chunk records whether it is compressed, so the
/// policy can change without affecting what a reader accepts.
/// </para>
/// </remarks>
internal static class CompressionPolicy
{
    /// <summary>
    /// The fraction of a chunk, as a divisor of its length, compression must save for
    /// <see cref="ChunkCompression.WhenWorthwhile"/> to keep it compressed: a sixteenth, or 6.25%.
    /// </summary>
    internal const int MinimumSavingDivisor = 16;

    /// <summary>
    /// The extensions of formats whose content is already compressed or encrypted, which
    /// <see cref="CompressionMode.Selective"/> stores without trying to compress.
    /// </summary>
    private static readonly FrozenSet<string> PrecompressedExtensions = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        [
            ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".apng", ".gif", ".webp", ".heic", ".heif",
            ".avif", ".jxl", ".jp2", ".j2k",
            ".mp4", ".m4v", ".mkv", ".webm", ".mov", ".avi", ".wmv", ".asf", ".flv", ".f4v", ".mpg",
            ".mpeg", ".m2ts", ".mts", ".3gp", ".3g2", ".ogv", ".vob", ".rm", ".rmvb",
            ".mp3", ".aac", ".m4a", ".m4b", ".ogg", ".oga", ".opus", ".flac", ".wma", ".ape", ".wv",
            ".mka", ".amr",
            ".zip", ".zipx", ".7z", ".rar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz",
            ".lz", ".lzma", ".tlz", ".lz4", ".zst", ".tzst", ".br", ".cab", ".arj", ".lzh", ".z",
            ".jar", ".war", ".ear", ".apk", ".aab", ".ipa", ".xpi", ".crx", ".nupkg", ".snupkg",
            ".whl", ".deb", ".rpm", ".appx", ".appxbundle", ".msix", ".msixbundle", ".vsix", ".dmg",
            ".wim", ".esd", ".snap", ".squashfs", ".appimage",
            ".docx", ".docm", ".dotx", ".dotm", ".xlsx", ".xlsm", ".xlsb", ".xltx", ".xltm",
            ".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm", ".odt", ".ods", ".odp", ".odg",
            ".odf", ".ott", ".ots", ".otp", ".epub", ".xps", ".oxps", ".vsdx", ".3mf", ".kmz",
            ".cbz", ".cbr", ".pages", ".numbers",
            ".woff", ".woff2",
            ".gpg", ".pgp", ".age", ".kdbx", ".bzc",
        ]
    );

    /// <summary>
    /// Returns how chunks whose file is unknown are sealed under a compression mode, as when the
    /// benchmark times synthetic data that belongs to no file.
    /// </summary>
    /// <param name="mode">The compression mode the archive is written with.</param>
    /// <returns>How such chunks are sealed.</returns>
    internal static ChunkCompression ForMode(CompressionMode mode)
    {
        return mode switch
        {
            CompressionMode.Full => ChunkCompression.Always,
            CompressionMode.Selective => ChunkCompression.WhenWorthwhile,
            _ => ChunkCompression.Never,
        };
    }

    /// <summary>
    /// Returns how the chunks of a file are sealed under an archive's compression mode.
    /// </summary>
    /// <param name="mode">The compression mode the archive is written with.</param>
    /// <param name="relativePath">The file's path relative to the backup root, whose extension <see cref="CompressionMode.Selective"/> reads.</param>
    /// <returns>How the file's chunks are sealed.</returns>
    internal static ChunkCompression ForFile(CompressionMode mode, string relativePath)
    {
        return mode is CompressionMode.Selective && IsPrecompressed(relativePath)
            ? ChunkCompression.Never
            : ForMode(mode);
    }

    /// <summary>
    /// Determines whether a compressed chunk saves enough to be sealed compressed under
    /// <see cref="ChunkCompression.WhenWorthwhile"/>.
    /// </summary>
    /// <param name="plaintextLength">The length of the chunk.</param>
    /// <param name="compressedLength">The length of its compressed form.</param>
    /// <returns>
    /// <see langword="true"/> when the compressed form is at least
    /// <see cref="MinimumSavingDivisor"/>-th of the chunk smaller.
    /// </returns>
    internal static bool IsWorthKeeping(int plaintextLength, int compressedLength)
    {
        return compressedLength <= plaintextLength - (plaintextLength / MinimumSavingDivisor)
            && compressedLength < plaintextLength;
    }

    /// <summary>
    /// Determines whether a file's extension names a format whose content is already compressed.
    /// </summary>
    /// <param name="relativePath">The file's path relative to the backup root.</param>
    /// <returns><see langword="true"/> when the extension is one of the known compressed formats.</returns>
    internal static bool IsPrecompressed(string relativePath)
    {
        return PrecompressedExtensions.Contains(Path.GetExtension(relativePath));
    }
}
