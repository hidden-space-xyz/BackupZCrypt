using System.Diagnostics;
using System.Security.Cryptography;

using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="ChunkReader"/>: where it reads a chunk from, what it refuses before
/// reading, and which failures it blames on the pack, so verification sets aside only packs whose
/// stored bytes are really damaged.
/// </summary>
/// <remarks>
/// The file system is substituted, so a pack can be made to vanish, move, or shrink at exactly the
/// moment the reader looks at it.
/// </remarks>
public sealed class ChunkReaderTests : IDisposable
{
    /// <summary>
    /// The chunks directory the packs are named under; only the substituted file system sees it.
    /// </summary>
    private static readonly string ChunksDir = Path.Join(Path.GetTempPath(), "bzc-chunk-reader-tests");

    /// <summary>
    /// The pack every chunk of these tests is recorded in.
    /// </summary>
    private static readonly string PackPath = BackupLayout.PackFilePath(ChunksDir, "0123456789abcdef0123456789abcdef");

    /// <summary>
    /// The plaintext of the chunk the tests read.
    /// </summary>
    private static readonly byte[] Content = "chunk reader content"u8.ToArray();

    /// <summary>
    /// The keys the helpers derived for the test, disposed of once it ends.
    /// </summary>
    private readonly List<ArchiveKeys> ownedKeys = [];

    /// <summary>
    /// Disposes of every key the helpers derived for the test.
    /// </summary>
    public void Dispose()
    {
        foreach (var keys in this.ownedKeys)
        {
            keys.Dispose();
        }
    }

    [Fact]
    internal async Task ReadFile_PackSetAsideByVerification_ReadsTheChunkFromTheSetAsideFile()
    {
        var (cipher, stored, chunk) = await this.SealAsync(offset: 7);
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath + BackupConstants.QuarantineExtension).Returns(true);
        _ = fileOperations.GetFileSize(PackPath + BackupConstants.QuarantineExtension).Returns(7L + stored.Length);
        _ = fileOperations
            .OpenReadStream(PackPath + BackupConstants.QuarantineExtension, Arg.Any<int>())
            .Returns(_ => new MemoryStream([.. new byte[7], .. stored]));
        await using MemoryStream destination = new();

        await new ChunkReader(fileOperations, ChunksDir, cipher)
            .ReadFileAsync(Entry(chunk), destination, Tracker(), null, TestContext.Current.CancellationToken);

        Assert.Equal(Content, destination.ToArray());
    }

    [Fact]
    internal async Task ReadFile_NeitherThePackNorASetAsideCopy_ReportsTheChunkMissing()
    {
        var (cipher, _, chunk) = await this.SealAsync(offset: 0);
        var fileOperations = Substitute.For<IFileOperationsService>();
        List<string> damaged = [];

        _ = await Assert.ThrowsAsync<MissingChunkException>(
            () => new ChunkReader(fileOperations, ChunksDir, cipher).ReadFileAsync(
                Entry(chunk),
                Stream.Null,
                Tracker(),
                (pack, _) => damaged.Add(pack),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Empty(damaged);
    }

    [Fact]
    internal async Task ReadFile_ChunkRecordedWithAnImpossibleLength_IsRefusedBeforeReadingAndNotBlamedOnThePack()
    {
        var (cipher, _, chunk) = await this.SealAsync(offset: 0);
        var fileOperations = Substitute.For<IFileOperationsService>();
        List<string> damaged = [];

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => new ChunkReader(fileOperations, ChunksDir, cipher).ReadFileAsync(
                Entry(chunk with { Length = chunk.Length + 1 }),
                Stream.Null,
                Tracker(),
                (pack, _) => damaged.Add(pack),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Multiple(
            () => Assert.Empty(damaged),
            () => _ = fileOperations.DidNotReceiveWithAnyArgs().OpenReadStream(default!, default)
        );
    }

    [Fact]
    internal async Task ReadFile_PackTooShortToHoldTheChunk_IsBlamedOnThePack()
    {
        var (cipher, stored, chunk) = await this.SealAsync(offset: 0);
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath).Returns(true);
        _ = fileOperations.GetFileSize(PackPath).Returns(stored.Length - 1L);
        List<(string Pack, string Hash)> damaged = [];

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => new ChunkReader(fileOperations, ChunksDir, cipher).ReadFileAsync(
                Entry(chunk),
                Stream.Null,
                Tracker(),
                (pack, hash) => damaged.Add((pack, hash)),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal([(PackPath, chunk.Hash)], damaged);
    }

    [Fact]
    internal async Task ReadFile_PackThatShrinksWhileItIsRead_FailsWithoutBlamingThePack()
    {
        var (cipher, stored, chunk) = await this.SealAsync(offset: 0);
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath).Returns(true);
        _ = fileOperations.GetFileSize(PackPath).Returns((long)stored.Length);
        _ = fileOperations.OpenReadStream(PackPath, Arg.Any<int>()).Returns(_ => new MemoryStream(stored[..^1]));
        List<string> damaged = [];

        _ = await Assert.ThrowsAsync<EndOfStreamException>(
            () => new ChunkReader(fileOperations, ChunksDir, cipher).ReadFileAsync(
                Entry(chunk),
                Stream.Null,
                Tracker(),
                (pack, _) => damaged.Add(pack),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Empty(damaged);
    }

    /// <summary>
    /// Seals <see cref="Content"/> under a fixed AEGIS-256 key, disposed of once the test ends, recording
    /// it at the given offset of the test pack.
    /// </summary>
    /// <param name="offset">The chunk's offset in the pack.</param>
    /// <returns>The cipher the chunk was sealed with, its stored bytes, and its reference.</returns>
    private async Task<(ChunkCipherSet Cipher, byte[] Stored, ChunkManifestChunkRef Chunk)> SealAsync(int offset)
    {
        var masterKey = new byte[EncryptionConstants.KeySize / 8];
        Array.Fill(masterKey, (byte)0x3C);
        Aegis256EncryptionStrategy encryption = new();
        var keys = ArchiveKeys.FromMasterKey(masterKey, encryption);
        this.ownedKeys.Add(keys);
        var cipher = ChunkCipherSet.For(keys, encryption, new ZstdCompressionStrategy());
        var hash = SHA256.HashData(Content);
        var (stored, _) = await cipher.Sealer.SealAsync(Content, hash, ChunkCompression.Never, CancellationToken.None);

        return (
            cipher,
            stored,
            new ChunkManifestChunkRef(
                Convert.ToBase64String(hash),
                Content.Length,
                "0123456789abcdef0123456789abcdef",
                offset,
                stored.Length
            )
        );
    }

    /// <summary>
    /// Builds the entry of a file made of one chunk.
    /// </summary>
    /// <param name="chunk">The file's chunk.</param>
    /// <returns>The entry.</returns>
    private static ChunkManifestFileEntry Entry(ChunkManifestChunkRef chunk)
    {
        return new ChunkManifestFileEntry("file.txt", chunk.Size, [chunk], DateTime.UnixEpoch);
    }

    /// <summary>
    /// Creates a progress tracker that reports nowhere.
    /// </summary>
    /// <returns>The tracker.</returns>
    private static ProgressTracker Tracker()
    {
        return new ProgressTracker(null, Stopwatch.StartNew(), 1, 0);
    }
}
