using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the names and size limits of the backup folder layout that existing backups are read by.
/// </summary>
public sealed class BackupConstantsTests
{
    [Fact]
    internal void LayoutNames_AreTheOnesExistingBackupsUse()
    {
        Assert.Equal("manifest.bzc", BackupConstants.ManifestFileName);
        Assert.Equal("chunks", BackupConstants.ChunksDirectoryName);
        Assert.Equal("backup.lock", BackupConstants.LockFileName);
        Assert.Equal(".bzc", BackupConstants.AppFileExtension);
        Assert.Equal(".tmp", BackupConstants.TemporaryFileExtension);
        Assert.Equal(".corrupt", BackupConstants.QuarantineExtension);
    }

    [Fact]
    internal void SizeLimits_AreTheOnesReadersEnforce()
    {
        Assert.Equal(4 * 1024 * 1024, BackupConstants.MaximumChunkSize);
        Assert.Equal(16 * 1024 * 1024, BackupConstants.MaximumPackSize);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void LargestStoredChunk_FitsInAPack_EvenWhenCompressionExpandsIt(EncryptionAlgorithm algorithm)
    {
        var largestContent = TestCrypto.Compression.GetMaximumCompressedLength(BackupConstants.MaximumChunkSize);

        Assert.True(largestContent + ChunkCrypto.GetSealOverhead(algorithm) <= BackupConstants.MaximumPackSize);
        Assert.Equal(BackupConstants.MaximumPackSize, LengthPadding.GetPaddedLength(BackupConstants.MaximumPackSize));
    }
}
