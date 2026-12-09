using System.Collections.Frozen;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Decides, from an archive's <see cref="CompressionMode"/>, how the chunks of each file are sealed.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CompressionMode.Selective"/> decides by the file's extension alone. A file whose
/// extension names a format that is already compressed, such as a photo, a video, a song, an archive,
/// or an Office document, is stored as it is without being tried, which saves the time compressing it
/// would take for next to no gain. Every chunk of any other file is compressed and stored compressed,
/// however much or little it shrinks, exactly as <see cref="CompressionMode.Full"/> stores it.
/// </para>
/// <para>
/// None of this is part of the archive format: each chunk records whether it is compressed, so the
/// policy can change without affecting what a reader accepts.
/// </para>
/// </remarks>
internal static class CompressionPolicy
{
    /// <summary>
    /// The extensions of formats whose content is already compressed or encrypted, which
    /// <see cref="CompressionMode.Selective"/> stores without trying to compress.
    /// </summary>
    /// <remarks>
    /// The list keeps to formats that are compressed always or almost always and are common in the
    /// folders people back up: photos and the raw formats of Canon and Nikon cameras, video, music,
    /// compressed archives, installers and software packages, Office, OpenDocument and iWork
    /// documents, e-books and comics, web fonts, and encrypted files, the packs and manifest of another
    /// backup among them. A format that is often stored uncompressed is compressed instead, such as
    /// PDF, TIFF, WAV, ISO disk images, executables, and the DNG, ARW and RAF raw formats; so is
    /// <c>.ts</c>, which names both MPEG transport streams and TypeScript sources.
    /// </remarks>
    private static readonly FrozenSet<string> PrecompressedExtensions = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        [
            ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".webp", ".heic", ".heif", ".avif", ".jxl",
            ".cr2", ".cr3", ".nef",
            ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".flv", ".mpg", ".mpeg", ".vob",
            ".mts", ".m2ts", ".3gp",
            ".mp3", ".m4a", ".m4b", ".aac", ".ogg", ".opus", ".wma", ".flac", ".ape",
            ".zip", ".zipx", ".7z", ".rar", ".cab", ".gz", ".tgz", ".bz2", ".tbz2", ".xz", ".txz",
            ".zst", ".lz4", ".br",
            ".msi", ".msix", ".msixbundle", ".dmg", ".pkg", ".deb", ".rpm", ".appimage", ".apk",
            ".ipa", ".jar", ".nupkg", ".whl",
            ".docx", ".docm", ".xlsx", ".xlsm", ".xlsb", ".pptx", ".pptm", ".ppsx", ".vsdx",
            ".odt", ".ods", ".odp", ".pages", ".numbers", ".key", ".epub", ".cbz", ".cbr",
            ".woff", ".woff2",
            ".gpg", ".pgp", ".age", ".kdbx", ".hc", BackupConstants.AppFileExtension,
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
        return mode is CompressionMode.Full or CompressionMode.Selective
            ? ChunkCompression.Always
            : ChunkCompression.Never;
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
    /// Determines whether a file's extension names a format whose content is already compressed.
    /// </summary>
    /// <param name="relativePath">The file's path relative to the backup root.</param>
    /// <returns><see langword="true"/> when the extension is one of the known compressed formats.</returns>
    internal static bool IsPrecompressed(string relativePath)
    {
        return PrecompressedExtensions.Contains(Path.GetExtension(relativePath));
    }
}
