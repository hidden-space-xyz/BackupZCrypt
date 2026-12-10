using System.Security.Cryptography;

using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ManifestEntries"/>, which rejects a malformed or crafted manifest before any
/// operation acts on it.
/// </summary>
public sealed class ManifestEntriesTests
{
    private const string Pack = "0123456789abcdef0123456789abcdef";

    private static readonly DateTime Time = new(2024, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    internal void AManifestWhoseFilesShareChunksAtOneLocationIsValid()
    {
        var shared = Chunk(1);

        ManifestEntries.Validate(
            [
                Entry("a.txt", shared, Chunk(2)),
                Entry("b.txt", shared),
                Entry("B.TXT", Chunk(3, offset: BackupConstants.MaximumPackSize - 100, length: 100)),
                Entry("empty.txt"),
            ]
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("/abs.txt")]
    [InlineData("../escape.txt")]
    [InlineData("a/./b.txt")]
    [InlineData("a\\b.txt")]
    internal void AnInvalidEntryPathIsRejected(string path)
    {
        _ = Assert.Throws<InvalidDataException>(() => ManifestEntries.Validate([Entry(path, Chunk(1))]));
    }

    [Fact]
    internal void ADuplicatedPathIsRejected()
    {
        _ = Assert.Throws<InvalidDataException>(
            () => ManifestEntries.Validate([Entry("a.txt", Chunk(1)), Entry("a.txt", Chunk(2))])
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(BackupConstants.MaximumChunkSize + 1)]
    internal void AnImpossibleChunkSizeIsRejected(int size)
    {
        _ = Assert.Throws<InvalidDataException>(() => ManifestEntries.Validate([Entry("a.txt", Chunk(1, size: size))]));
    }

    [Fact]
    internal void TheLargestChunkSizeIsAccepted()
    {
        ManifestEntries.Validate([Entry("a.txt", Chunk(1, size: BackupConstants.MaximumChunkSize))]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("../../../../etc/passwd.......xx")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    internal void AMalformedPackNameIsRejected(string pack)
    {
        _ = Assert.Throws<InvalidDataException>(() => ManifestEntries.Validate([Entry("a.txt", Chunk(1) with { Pack = pack })]));
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(0, 0)]
    [InlineData(0, -5)]
    [InlineData(BackupConstants.MaximumPackSize - 9, 10)]
    [InlineData(int.MaxValue, int.MaxValue)]
    internal void AChunkOutsideAPackIsRejected(int offset, int length)
    {
        _ = Assert.Throws<InvalidDataException>(
            () => ManifestEntries.Validate([Entry("a.txt", Chunk(1, offset: offset, length: length))])
        );
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    [InlineData("")]
    internal void AHashThatIsNotAChunkHashIsRejected(string hash)
    {
        _ = Assert.Throws<CryptographicException>(() => ManifestEntries.Validate([Entry("a.txt", Chunk(1) with { Hash = hash })]));
    }

    [Fact]
    internal void AHashInANonCanonicalBase64SpellingIsRejected()
    {
        var canonical = Hash(0);
        var variant = canonical[..^2] + "B=";

        Assert.Equal(Convert.FromBase64String(canonical), Convert.FromBase64String(variant));
        _ = Assert.Throws<CryptographicException>(() => ManifestEntries.Validate([Entry("a.txt", Chunk(0) with { Hash = variant })]));
    }

    [Theory]
    [InlineData("size")]
    [InlineData("pack")]
    [InlineData("offset")]
    [InlineData("length")]
    [InlineData("compressed")]
    internal void OneHashRecordedWithTwoDescriptionsIsRejected(string differing)
    {
        var first = Chunk(1);
        var second = differing switch
        {
            "size" => first with { Size = first.Size + 1 },
            "pack" => first with { Pack = "fedcba9876543210fedcba9876543210" },
            "offset" => first with { Offset = first.Offset + 1 },
            "length" => first with { Length = first.Length + 1 },
            _ => first with { Compressed = true },
        };

        _ = Assert.Throws<InvalidDataException>(() => ManifestEntries.Validate([Entry("a.txt", first), Entry("b.txt", second)]));
    }

    [Fact]
    internal void DecodingReturnsTheBytesOfAValueOfTheExactLength()
    {
        Assert.Equal([1, 2, 3], ManifestEntries.DecodeBase64FixedLength("AQID", 3, "bad"));
    }

    [Fact]
    internal void DecodingRejectsAValueOfAnotherLength()
    {
        var exception = Assert.Throws<CryptographicException>(() => ManifestEntries.DecodeBase64FixedLength("AQID", 4, "bad length"));

        Assert.Equal("bad length", exception.Message);
    }

    [Fact]
    internal void DecodingRejectsTextThatIsNotBase64()
    {
        var exception = Assert.Throws<CryptographicException>(() => ManifestEntries.DecodeBase64FixedLength("@@@@", 3, "bad text"));

        Assert.Equal("bad text", exception.Message);
        _ = Assert.IsType<FormatException>(exception.InnerException);
    }

    [Fact]
    internal void AFileWithTheRecordedSizeAndTimeIsUnchanged()
    {
        var entry = Entry("a.txt", Chunk(1, size: 100)) with { LastWriteTimeUtc = Time };

        Assert.True(ManifestEntries.IsUnchanged(entry, Metadata(100, Time)));
        Assert.True(ManifestEntries.IsUnchanged(entry, Metadata(100, Time.ToLocalTime())));
    }

    [Theory]
    [InlineData(99, 0)]
    [InlineData(101, 0)]
    [InlineData(100, 1)]
    [InlineData(100, -1)]
    internal void AnyDifferenceInSizeOrTimeMeansTheFileChanged(long size, long tickOffset)
    {
        var entry = Entry("a.txt", Chunk(1, size: 100)) with { LastWriteTimeUtc = Time };

        Assert.False(ManifestEntries.IsUnchanged(entry, Metadata(size, Time.AddTicks(tickOffset))));
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, ManifestFileAttributes.ReadOnly)]
    [InlineData(false, true, ManifestFileAttributes.Hidden)]
    [InlineData(true, true, ManifestFileAttributes.ReadOnly | ManifestFileAttributes.Hidden)]
    internal void MetadataIsAttachedToTheEntry(bool readOnly, bool hidden, ManifestFileAttributes? expected)
    {
        var entry = Entry("dir/a.txt", Chunk(1));
        var unspecified = DateTime.SpecifyKind(Time, DateTimeKind.Unspecified);

        var updated = ManifestEntries.WithMetadata(entry, new FileMetadata(5, unspecified, readOnly, hidden, 420));

        Assert.Equal(expected, updated.Attributes);
        Assert.Equal(Time, updated.LastWriteTimeUtc);
        Assert.Equal(DateTimeKind.Utc, updated.LastWriteTimeUtc.Kind);
        Assert.Equal(420, updated.UnixMode);
        Assert.Equal(entry.OriginalPath, updated.OriginalPath);
        Assert.Same(entry.Chunks, updated.Chunks);
    }

    private static string Hash(byte seed)
    {
        return Convert.ToBase64String(Enumerable.Repeat(seed, EncryptionConstants.ChunkHashSize).ToArray());
    }

    private static ChunkManifestChunkRef Chunk(byte seed, int size = 100, int offset = 0, int length = 140)
    {
        return new ChunkManifestChunkRef(Hash(seed), size, Pack, offset, length);
    }

    private static ChunkManifestFileEntry Entry(string path, params ChunkManifestChunkRef[] chunks)
    {
        return new ChunkManifestFileEntry(path, chunks, Time);
    }

    private static FileMetadata Metadata(long size, DateTime lastWriteTime)
    {
        return new FileMetadata(size, lastWriteTime, false, false, null);
    }
}
