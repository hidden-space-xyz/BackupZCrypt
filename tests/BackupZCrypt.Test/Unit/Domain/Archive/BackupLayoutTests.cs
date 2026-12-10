using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="BackupLayout"/>, which decides which names in a backup folder belong to
/// this program and may therefore be cleaned up.
/// </summary>
/// <remarks>
/// The writer names its temporary files with <see cref="BackupLayout.NewTemporaryFileName"/> and its
/// packs with <see cref="BackupLayout.NewPackName"/>, and the cleanup recognizes them with
/// <see cref="BackupLayout.IsTemporaryFileName"/> and <see cref="BackupLayout.IsPackFileName"/>; if
/// the two drifted apart, a crashed run's leftovers would never be pruned and a create would refuse a
/// folder that holds nothing but a backup.
/// </remarks>
public sealed class BackupLayoutTests
{
    /// <summary>
    /// A valid pack file name: 32 hexadecimal characters and the archive's file extension.
    /// </summary>
    private static readonly string PackFileName = new string('a', 32) + BackupConstants.AppFileExtension;

    [Fact]
    internal void NewTemporaryFileName_IsRecognizedAsTemporaryAndAsNothingElse()
    {
        var name = BackupLayout.NewTemporaryFileName();

        Assert.Multiple(
            () => Assert.True(BackupLayout.IsTemporaryFileName(name)),
            () => Assert.False(BackupLayout.IsPackFileName(name)),
            () => Assert.False(BackupLayout.IsQuarantinedPackFileName(name)),
            () => Assert.Equal(name, Path.GetFileName(name))
        );
    }

    [Fact]
    internal void NewTemporaryFileName_IsFreshOnEveryCall()
    {
        Assert.NotEqual(BackupLayout.NewTemporaryFileName(), BackupLayout.NewTemporaryFileName());
    }

    [Theory]
    [InlineData(".0123456789abcdef01234567.tmp", true)]
    [InlineData(".0123456789ABCDEF01234567.TMP", true)]
    [InlineData("0123456789abcdef01234567.tmp", false)]
    [InlineData(".0123456789abcdef0123456.tmp", false)]
    [InlineData(".0123456789abcdef012345678.tmp", false)]
    [InlineData(".0123456789abcdef0123456g.tmp", false)]
    [InlineData(".0123456789abcdef01234567.txt", false)]
    internal void IsTemporaryFileName_AcceptsOnlyTheWrittenShape(string name, bool expected)
    {
        Assert.Equal(expected, BackupLayout.IsTemporaryFileName(name));
    }

    [Fact]
    internal void PackFileNames_AreRecognizedPlainAndQuarantined()
    {
        Assert.Multiple(
            () => Assert.True(BackupLayout.IsPackFileName(PackFileName)),
            () => Assert.False(BackupLayout.IsQuarantinedPackFileName(PackFileName)),
            () => Assert.True(BackupLayout.IsQuarantinedPackFileName(PackFileName + BackupConstants.QuarantineExtension)),
            () => Assert.False(BackupLayout.IsPackFileName(PackFileName + BackupConstants.QuarantineExtension)),
            () => Assert.False(BackupLayout.IsPackFileName("g" + PackFileName[1..])),
            () => Assert.False(BackupLayout.IsPackFileName(new string('a', 64) + BackupConstants.AppFileExtension))
        );
    }

    [Fact]
    internal void NewPackName_IsAWellFormedFreshNameWhoseFileTheLayoutRecognizes()
    {
        var name = BackupLayout.NewPackName();
        var path = BackupLayout.PackFilePath(Path.Join("backup", "chunks"), name);

        Assert.Multiple(
            () => Assert.True(BackupLayout.IsPackName(name)),
            () => Assert.NotEqual(name, BackupLayout.NewPackName()),
            () => Assert.Equal(Path.Join("backup", "chunks", name + BackupConstants.AppFileExtension), path),
            () => Assert.True(BackupLayout.IsPackFileName(Path.GetFileName(path)))
        );
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", false)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0", false)]
    [InlineData("0123456789abcdef0123456789abcdeg", false)]
    [InlineData("../../0123456789abcdef0123456789", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    internal void IsPackName_AcceptsOnlyLowercaseHexOfTheWrittenLength(string? name, bool expected)
    {
        Assert.Equal(expected, BackupLayout.IsPackName(name));
    }
}
