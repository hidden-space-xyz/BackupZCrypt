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
    [InlineData(CompressionMode.Selective, ChunkCompression.WhenWorthwhile)]
    [InlineData((CompressionMode)99, ChunkCompression.Never)]
    internal void ForMode_MapsEveryModeToHowItsChunksAreSealed(CompressionMode mode, ChunkCompression expected)
    {
        Assert.Equal(expected, CompressionPolicy.ForMode(mode));
    }

    [Theory]
    [InlineData(CompressionMode.Selective, "docs/notes.txt", ChunkCompression.WhenWorthwhile)]
    [InlineData(CompressionMode.Selective, "data/database.sqlite", ChunkCompression.WhenWorthwhile)]
    [InlineData(CompressionMode.Selective, "Makefile", ChunkCompression.WhenWorthwhile)]
    [InlineData(CompressionMode.Selective, "photos.zip/readme.md", ChunkCompression.WhenWorthwhile)]
    [InlineData(CompressionMode.Selective, "photos/holiday.jpg", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "photos/HOLIDAY.JPEG", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "music/song.flac", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "video/clip.mp4", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "backups/site.tar.gz", ChunkCompression.Never)]
    [InlineData(CompressionMode.Selective, "work/report.docx", ChunkCompression.Never)]
    [InlineData(CompressionMode.Full, "photos/holiday.jpg", ChunkCompression.Always)]
    [InlineData(CompressionMode.Full, "docs/notes.txt", ChunkCompression.Always)]
    [InlineData(CompressionMode.None, "docs/notes.txt", ChunkCompression.Never)]
    internal void ForFile_SelectiveSkipsFormatsThatAreAlreadyCompressed(
        CompressionMode mode,
        string relativePath,
        ChunkCompression expected
    )
    {
        Assert.Equal(expected, CompressionPolicy.ForFile(mode, relativePath));
    }

    [Theory]
    [InlineData(1600, 1500, true)]
    [InlineData(1600, 1501, false)]
    [InlineData(1600, 1600, false)]
    [InlineData(1600, 1700, false)]
    [InlineData(10, 9, true)]
    [InlineData(10, 10, false)]
    internal void IsWorthKeeping_KeepsOnlyAFormASixteenthSmallerOrMore(
        int plaintextLength,
        int compressedLength,
        bool expected
    )
    {
        Assert.Equal(expected, CompressionPolicy.IsWorthKeeping(plaintextLength, compressedLength));
    }
}
