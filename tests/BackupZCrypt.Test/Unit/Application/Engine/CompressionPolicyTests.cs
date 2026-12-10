using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="CompressionPolicy"/>, which decides from an archive's compression mode
/// how the chunks of each file are sealed.
/// </summary>
public sealed class CompressionPolicyTests
{
    [Theory]
    [InlineData(CompressionMode.None, ChunkCompression.Never)]
    [InlineData(CompressionMode.Full, ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, ChunkCompression.Always)]
    [InlineData((CompressionMode)99, ChunkCompression.Never)]
    internal void ForMode_MapsEveryModeToHowItsChunksAreSealed(CompressionMode mode, ChunkCompression expected)
    {
        Assert.Equal(expected, CompressionPolicy.ForMode(mode));
    }

    [Theory]
    [InlineData(CompressionMode.Automatic, "docs/notes.txt", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "data/database.sqlite", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "Makefile", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "photos.zip/readme.md", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "src/app.ts", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "work/manual.pdf", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "photos/IMG_0001.dng", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "photos/scan.tif", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "music/master.wav", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "backups/site.tar", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "images/ubuntu.iso", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "tools/setup.exe", ChunkCompression.Always)]
    [InlineData(CompressionMode.Automatic, "photos/holiday.jpg", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "photos/HOLIDAY.JPEG", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "photos/IMG_0002.heic", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "photos/IMG_0003.CR3", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "music/song.flac", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "video/clip.mp4", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "backups/site.tar.gz", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "downloads/installer.msi", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "work/report.docx", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "work/slides.key", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "vault/private.hc", ChunkCompression.Never)]
    [InlineData(CompressionMode.Automatic, "old-backup/manifest.bzc", ChunkCompression.Never)]
    [InlineData(CompressionMode.Full, "photos/holiday.jpg", ChunkCompression.Always)]
    [InlineData(CompressionMode.Full, "docs/notes.txt", ChunkCompression.Always)]
    [InlineData(CompressionMode.None, "docs/notes.txt", ChunkCompression.Never)]
    internal void ForFile_AutomaticCompressesEveryFileButThoseWhoseExtensionNamesACompressedFormat(
        CompressionMode mode,
        string relativePath,
        ChunkCompression expected
    )
    {
        Assert.Equal(expected, CompressionPolicy.ForFile(mode, relativePath));
    }
}
