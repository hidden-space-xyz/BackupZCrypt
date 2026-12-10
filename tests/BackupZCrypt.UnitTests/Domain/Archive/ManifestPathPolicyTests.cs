using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the rules that keep a manifest entry path, whether from a hostile source tree or a crafted
/// manifest, from steering a restore write outside the destination.
/// </summary>
public sealed class ManifestPathPolicyTests
{
    [Theory]
    [InlineData("file.txt", true)]
    [InlineData("folder/sub folder/file.txt", true)]
    [InlineData(".hidden", true)]
    [InlineData("..data", true)]
    [InlineData("data..", true)]
    [InlineData("...", true)]
    [InlineData("caf\u00E9/na\u00EFve.txt", true)]
    [InlineData("\u65E5\u672C/\uD83D\uDE00.txt", true)]
    [InlineData("C:/Windows/System32", true)]
    [InlineData("a:b/c|d", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("\t\r\n", false)]
    [InlineData("/", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("//server/share/file", false)]
    [InlineData("file\0.txt", false)]
    [InlineData("folder/\0", false)]
    [InlineData("..\\..\\escape.txt", false)]
    [InlineData("folder\\file.txt", false)]
    [InlineData("\\\\server\\share\\file", false)]
    [InlineData("C:\\Windows\\win.ini", false)]
    [InlineData("cafe\u0301.txt", false)]
    [InlineData("A\u030A/file", false)]
    [InlineData("..", false)]
    [InlineData("../escape.txt", false)]
    [InlineData("folder/../../escape.txt", false)]
    [InlineData("folder/..", false)]
    [InlineData(".", false)]
    [InlineData("./file.txt", false)]
    [InlineData("folder/./file.txt", false)]
    [InlineData("folder//file.txt", false)]
    [InlineData("folder/", false)]
    internal void ValidateRelative_AcceptsOnlyRelativeCanonicalPathsFreeOfTraversal(string? path, bool accepted)
    {
        var exception = Record.Exception(() => ManifestPathPolicy.ValidateRelative(path!));

        if (accepted)
        {
            Assert.Null(exception);
        }
        else
        {
            _ = Assert.IsType<InvalidDataException>(exception);
        }
    }

    [Theory]
    [InlineData("high")]
    [InlineData("low")]
    internal void ValidateRelative_RefusesAPathThatIsNotValidUnicode(string surrogate)
    {
        var path = "folder/file" + (surrogate is "high" ? '\uD800' : '\uDC00') + ".txt";

        _ = Assert.Throws<InvalidDataException>(() => ManifestPathPolicy.ValidateRelative(path));
    }

    [Theory]
    [InlineData("folder/file.txt", true)]
    [InlineData(" leading space", true)]
    [InlineData("caf\u00E9/na\u00EFve.txt", true)]
    [InlineData("CONSOLE", true)]
    [InlineData("COM0", true)]
    [InlineData("nul-device", true)]
    [InlineData("CON", false)]
    [InlineData("con", false)]
    [InlineData("folder/con.txt", false)]
    [InlineData("aux.c", false)]
    [InlineData("NUL .txt", false)]
    [InlineData("PRN", false)]
    [InlineData("com1.log", false)]
    [InlineData("COM9", false)]
    [InlineData("lpt1", false)]
    [InlineData("LPT9.tar.gz", false)]
    [InlineData("a<b", false)]
    [InlineData("a>b", false)]
    [InlineData("C:/Windows", false)]
    [InlineData("a\"b", false)]
    [InlineData("a|b", false)]
    [InlineData("what?", false)]
    [InlineData("glob*", false)]
    [InlineData("back\\slash", false)]
    [InlineData("bell\u0007", false)]
    [InlineData("delete\u007F", false)]
    [InlineData("folder/trailing dot.", false)]
    [InlineData("trailing space /file", false)]
    internal void IsValidWindowsPath_RefusesReservedCharactersTrailingDotsAndSpacesAndDeviceNames(
        string path,
        bool expected
    )
    {
        Assert.Equal(expected, ManifestPathPolicy.IsValidWindowsPath(path));
    }

    [Fact]
    internal void IsValidWindowsPath_WithNullPath_Throws()
    {
        Assert.Equal(
            "relativePath",
            Assert.Throws<ArgumentNullException>(() => ManifestPathPolicy.IsValidWindowsPath(null!)).ParamName
        );
    }

    [Fact]
    internal void IsValidOnThisSystem_AppliesTheWindowsRulesOnlyOnWindows()
    {
        Assert.True(ManifestPathPolicy.IsValidOnThisSystem("folder/file.txt"));
        Assert.Equal(!OperatingSystem.IsWindows(), ManifestPathPolicy.IsValidOnThisSystem("folder/aux.c"));
        Assert.Equal(!OperatingSystem.IsWindows(), ManifestPathPolicy.IsValidOnThisSystem("C:/Windows"));
    }

    [Theory]
    [InlineData("folder\\file.txt", "folder/file.txt")]
    [InlineData("folder/file.txt", "folder/file.txt")]
    [InlineData("cafe\u0301\\A\u030A", "caf\u00E9/\u00C5")]
    internal void Canonicalize_UsesForwardSlashesAndCompositionFormC(string path, string expected)
    {
        Assert.Equal(expected, ManifestPathPolicy.Canonicalize(path), StringComparer.Ordinal);
    }

    [Fact]
    internal void ToManifestPath_ConvertsHostSeparatorsAndRefusesABackslashThatIsPartOfAUnixName()
    {
        var decomposed = "cafe\u0301" + Path.DirectorySeparatorChar + "file.txt";

        Assert.Equal("caf\u00E9/file.txt", ManifestPathPolicy.ToManifestPath(decomposed), StringComparer.Ordinal);

        if (Path.DirectorySeparatorChar is '\\')
        {
            Assert.Equal("folder/file.txt", ManifestPathPolicy.ToManifestPath("folder\\file.txt"));
        }
        else
        {
            _ = Assert.Throws<InvalidDataException>(() => ManifestPathPolicy.ToManifestPath("folder\\file.txt"));
        }
    }

    [Fact]
    internal void ToManifestPath_RefusesANameThatIsNotValidUnicode()
    {
        string[] unpairedSurrogates = ["bad\ud800.txt", "bad\udc00.txt", "folder\udbff"];

        Assert.All(
            unpairedSurrogates,
            static relativePath => Assert.Throws<InvalidDataException>(() => ManifestPathPolicy.ToManifestPath(relativePath))
        );
    }

    [Fact]
    internal void ToPlatformPath_ReplacesEverySeparatorWithTheHostSeparator()
    {
        var separator = Path.DirectorySeparatorChar;

        Assert.Equal(
            "a" + separator + "b" + separator + "c.txt",
            ManifestPathPolicy.ToPlatformPath("a/b/c.txt")
        );
    }

    [Theory]
    [InlineData("file.txt")]
    [InlineData("folder/sub/file.txt")]
    [InlineData("caf\u00E9/\uD83D\uDE00")]
    internal void ToManifestPath_OfAPlatformPath_RestoresTheManifestPath(string manifestPath)
    {
        var roundTripped = ManifestPathPolicy.ToManifestPath(ManifestPathPolicy.ToPlatformPath(manifestPath));

        Assert.Equal(manifestPath, roundTripped, StringComparer.Ordinal);
        ManifestPathPolicy.ValidateRelative(roundTripped);
    }
}
