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
    [InlineData(CompressionMode.Selective, ChunkCompression.Always)]
    [InlineData((CompressionMode)99, ChunkCompression.Never)]
    internal void ForMode_MapsEveryModeToHowItsChunksAreSealed(CompressionMode mode, ChunkCompression expected)
    {
        Assert.Equal(expected, CompressionPolicy.ForMode(mode));
    }

    [Theory]
    [InlineData(CompressionMode.Selective, "docs/notes.txt", ChunkCompression.Always)]
    [InlineData(CompressionMode.Selective, "data/database.sqlite", ChunkCompression.Always)]
    [InlineData(CompressionMode.Selective, "Makefile", ChunkCompression.Always)]
    [InlineData(CompressionMode.Selective, "photos.zip/readme.md", ChunkCompression.Always)]
    [InlineData(CompressionMode.Selective, "photos/holiday.jpg", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "photos/HOLIDAY.JPEG", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "music/song.flac", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "video/clip.mp4", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "backups/site.tar.gz", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "work/report.docx", ChunkCompression.Never)]
    [InlineData(CompressionMode.Full, "photos/holiday.jpg", ChunkCompression.Always)]
    [InlineData(CompressionMode.Full, "docs/notes.txt", ChunkCompression.Always)]
    [InlineData(CompressionMode.None, "docs/notes.txt", ChunkCompression.Never)]
    internal void ForFile_SelectiveCompressesEveryFileButThoseWhoseExtensionNamesACompressedFormat(
        CompressionMode mode,
        string relativePath,
        ChunkCompression expected
    )
    {
        Assert.Equal(expected, CompressionPolicy.ForFile(mode, relativePath));
    }
}
