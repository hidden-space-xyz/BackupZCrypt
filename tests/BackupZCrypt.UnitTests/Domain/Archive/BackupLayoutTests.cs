using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the names this program gives the files it writes into a backup folder, and how it recognizes
/// them again so cleanup never touches anything else.
/// </summary>
public sealed class BackupLayoutTests
{
    private const string Pack = "0123456789abcdef0123456789abcdef";

    [Fact]
    internal void NewPackName_IsAFreshNameOfTheOnlyShapeAManifestMayName()
    {
        var first = BackupLayout.NewPackName();
        var second = BackupLayout.NewPackName();

        Assert.Matches("^[0-9a-f]{32}$", first);
        Assert.True(BackupLayout.IsPackName(first));
        Assert.True(BackupLayout.IsPackFileName(first + ".bzc"));
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(Pack, true)]
    [InlineData("ffffffffffffffffffffffffffffffff", true)]
    [InlineData("0123456789ABCDEF0123456789abcdef", false)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0", false)]
    [InlineData("0123456789abcdef0123456789abcdeg", false)]
    [InlineData("../../../../../../../../../../..", false)]
    [InlineData("..\\..\\..\\..\\..\\..\\..\\..\\..\\..\\..", false)]
    [InlineData("0123456789abcdef/123456789abcdef", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    internal void IsPackName_AcceptsOnlyLowercaseHexOfThePackNameLength(string? packName, bool expected)
    {
        Assert.Equal(expected, BackupLayout.IsPackName(packName));
    }

    [Fact]
    internal void PackFilePath_PlacesThePackInsideTheChunksDirectoryWithTheArchiveExtension()
    {
        var chunks = Path.Join("backup", "chunks");

        Assert.Equal(Path.Join(chunks, Pack + ".bzc"), BackupLayout.PackFilePath(chunks, Pack));
    }

    [Theory]
    [InlineData(Pack + ".bzc", true)]
    [InlineData(Pack + ".BZC", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF.bzc", true)]
    [InlineData("0123456789abcdef0123456789abcde.bzc", false)]
    [InlineData("0123456789abcdef0123456789abcdefa.bzc", false)]
    [InlineData("0123456789abcdef0123456789abcdez.bzc", false)]
    [InlineData(Pack + ".bzz", false)]
    [InlineData(Pack, false)]
    [InlineData("manifest.bzc", false)]
    [InlineData(Pack + ".bzc.corrupt", false)]
    [InlineData("", false)]
    internal void IsPackFileName_RecognizesHexPackNamesWithTheArchiveExtensionInAnyCase(string fileName, bool expected)
    {
        Assert.Equal(expected, BackupLayout.IsPackFileName(fileName));
    }

    [Theory]
    [InlineData(Pack + ".bzc.corrupt", true)]
    [InlineData(Pack + ".BZC.CORRUPT", true)]
    [InlineData(Pack + ".corrupt", false)]
    [InlineData("manifest.bzc.corrupt", false)]
    [InlineData(".corrupt", false)]
    [InlineData(Pack + ".bzc", false)]
    internal void IsQuarantinedPackFileName_RecognizesOnlyAPackFileNameFollowedByTheQuarantineExtension(
        string fileName,
        bool expected
    )
    {
        Assert.Equal(expected, BackupLayout.IsQuarantinedPackFileName(fileName));
    }

    [Theory]
    [InlineData(".0123456789abcdef01234567.tmp", true)]
    [InlineData(".0123456789ABCDEF01234567.TMP", true)]
    [InlineData("0123456789abcdef01234567.tmp", false)]
    [InlineData("x0123456789abcdef01234567.tmp", false)]
    [InlineData(".0123456789abcdef0123456.tmp", false)]
    [InlineData(".0123456789abcdef012345678.tmp", false)]
    [InlineData(".0123456789abcdef0123456g.tmp", false)]
    [InlineData(".0123456789abcdef01234567.bzc", false)]
    [InlineData("settings.json.tmp", false)]
    internal void IsTemporaryFileName_RecognizesOnlyTheDotHexNamesThisProgramWrites(string fileName, bool expected)
    {
        Assert.Equal(expected, BackupLayout.IsTemporaryFileName(fileName));
    }

    [Fact]
    internal void NewTemporaryFileName_IsAFreshNameThatCleanupRecognizesAndNoPackNameMatches()
    {
        var first = BackupLayout.NewTemporaryFileName();
        var second = BackupLayout.NewTemporaryFileName();

        Assert.Matches("^\\.[0-9a-f]{24}\\.tmp$", first);
        Assert.True(BackupLayout.IsTemporaryFileName(first));
        Assert.False(BackupLayout.IsPackFileName(first));
        Assert.NotEqual(first, second);
    }

    [Fact]
    internal void FileNameRecognizers_WithNullName_Throw()
    {
        Assert.Equal("fileName", Assert.Throws<ArgumentNullException>(() => BackupLayout.IsPackFileName(null!)).ParamName);
        Assert.Equal(
            "fileName",
            Assert.Throws<ArgumentNullException>(() => BackupLayout.IsQuarantinedPackFileName(null!)).ParamName
        );
        Assert.Equal(
            "fileName",
            Assert.Throws<ArgumentNullException>(() => BackupLayout.IsTemporaryFileName(null!)).ParamName
        );
    }
}
