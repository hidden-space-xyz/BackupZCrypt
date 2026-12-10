using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="CompressionPolicy"/>.
/// </summary>
public sealed class CompressionPolicyTests
{
    [Theory]
    [InlineData(CompressionMode.Automatic, ChunkCompression.Always)]
    [InlineData(CompressionMode.Full, ChunkCompression.Always)]
    [InlineData(CompressionMode.None, ChunkCompression.Never)]
    [InlineData((CompressionMode)77, ChunkCompression.Never)]
    internal void TheModeAloneDecidesBeforeExtensionsAreConsidered(CompressionMode mode, ChunkCompression expected)
    {
        Assert.Equal(expected, CompressionPolicy.ForMode(mode));
    }

    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("PHOTO.JPG")]
    [InlineData("albums/2024/IMG_0001.HEIC")]
    [InlineData("music/song.flac")]
    [InlineData("backup.tar.gz")]
    [InlineData("report.docx")]
    [InlineData("vault.kdbx")]
    [InlineData("another-backup/manifest.bzc")]
    [InlineData("raw/DSC_0001.nef")]
    internal void AutomaticStoresKnownCompressedFormatsAsTheyAre(string path)
    {
        Assert.True(CompressionPolicy.IsPrecompressed(path));
        Assert.Equal(ChunkCompression.Never, CompressionPolicy.ForFile(CompressionMode.Automatic, path));
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("document.pdf")]
    [InlineData("scan.tiff")]
    [InlineData("audio.wav")]
    [InlineData("disk.iso")]
    [InlineData("tool.exe")]
    [InlineData("raw/DSC_0001.dng")]
    [InlineData("src/app.ts")]
    [InlineData("Makefile")]
    [InlineData("archive.zip.txt")]
    [InlineData("folder.jpg/readme")]
    internal void AutomaticCompressesEverythingElse(string path)
    {
        Assert.False(CompressionPolicy.IsPrecompressed(path));
        Assert.Equal(ChunkCompression.Always, CompressionPolicy.ForFile(CompressionMode.Automatic, path));
    }

    [Theory]
    [InlineData(CompressionMode.Full, ChunkCompression.Always)]
    [InlineData(CompressionMode.None, ChunkCompression.Never)]
    internal void OtherModesIgnoreTheExtension(CompressionMode mode, ChunkCompression expected)
    {
        Assert.Equal(expected, CompressionPolicy.ForFile(mode, "photo.jpg"));
        Assert.Equal(expected, CompressionPolicy.ForFile(mode, "notes.txt"));
    }
}
