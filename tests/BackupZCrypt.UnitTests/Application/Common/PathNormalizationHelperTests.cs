using BackupZCrypt.Application.Common;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Common;

/// <summary>
/// Tests for <see cref="PathNormalizationHelper"/>.
/// </summary>
public sealed class PathNormalizationHelperTests
{
    private static readonly char Separator = Path.DirectorySeparatorChar;

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("\"\"")]
    [InlineData("  \"   \"  ")]
    internal void BlankInputNormalizesToAnEmptyPathWithoutError(string rawPath)
    {
        Assert.Equal(string.Empty, PathNormalizationHelper.TryNormalize(rawPath, out var error));
        Assert.Null(error);
    }

    [Fact]
    internal void AnAbsolutePathIsResolvedToItsFullForm()
    {
        var raw = TestPaths.Root + Separator + "a" + Separator + ".." + Separator + "b" + Separator + "." + Separator + "c";

        Assert.Equal(TestPaths.Combine("b", "c"), PathNormalizationHelper.TryNormalize(raw, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    internal void TrailingSeparatorsAreRemoved(int count)
    {
        var raw = TestPaths.Combine("data") + new string(Separator, count);

        Assert.Equal(TestPaths.Combine("data"), PathNormalizationHelper.TryNormalize(raw, out var error));
        Assert.Null(error);
    }

    [Fact]
    internal void TheSeparatorOfARootIsKept()
    {
        Assert.Equal(TestPaths.SystemRoot, PathNormalizationHelper.TryNormalize(TestPaths.SystemRoot, out var error));
        Assert.Null(error);
    }

    [Fact]
    internal void SurroundingWhitespaceAndOnePairOfQuotesAreRemoved()
    {
        var raw = "  \" " + TestPaths.Combine("data") + " \"  ";

        Assert.Equal(TestPaths.Combine("data"), PathNormalizationHelper.TryNormalize(raw, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("relative/child")]
    [InlineData("\"")]
    internal void APathWithoutARootIsRejectedRatherThanResolvedAgainstTheWorkingDirectory(string rawPath)
    {
        Assert.Null(PathNormalizationHelper.TryNormalize(rawPath, out var error));

        MessageAssert.Equal(MessageAssert.Message(MessageCode.PathMustBeAbsoluteFormat, rawPath.Trim()), error!);
    }

    [Fact]
    internal void ARootRelativeWindowsPathIsRejected()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has drive-relative paths.");

        Assert.Null(PathNormalizationHelper.TryNormalize(@"\data", out var error));
        Assert.Equal(MessageCode.PathMustBeAbsoluteFormat, error!.Code);
    }

    [Fact]
    internal void ANullCharacterIsRejectedBeforeAnythingIsExpanded()
    {
        var raw = TestPaths.Combine("da\0ta");

        Assert.Null(PathNormalizationHelper.TryNormalize("\"" + raw + "\"", out var error));

        MessageAssert.Equal(MessageAssert.Message(MessageCode.PathInvalidCharactersFormat, raw), error!);
    }

    [Fact]
    internal void EnvironmentVariablesAreExpandedBeforeTheRootIsChecked()
    {
        var name = "BZC_UNIT_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, TestPaths.Root);

        try
        {
            var normalized = PathNormalizationHelper.TryNormalize("%" + name + "%" + Separator + "data", out var error);

            Assert.Null(error);
            Assert.Equal(TestPaths.Combine("data"), normalized);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Theory]
    [InlineData("da<ta")]
    [InlineData("da>ta")]
    [InlineData("da:ta")]
    [InlineData("da\"ta")]
    [InlineData("da|ta")]
    [InlineData("da?ta")]
    [InlineData("da*ta")]
    [InlineData("da\u0001ta")]
    internal void OnWindowsACharacterTheFileSystemRefusesIsRejectedByName(string name)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses these characters.");
        var raw = TestPaths.Combine(name);

        Assert.Null(PathNormalizationHelper.TryNormalize(raw, out var error));

        MessageAssert.Equal(MessageAssert.Message(MessageCode.PathInvalidCharactersFormat, raw), error!);
    }

    [Fact]
    internal void APathLongerThanWindowsCanResolveIsRejectedWithTheReason()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows limits the length of a resolved path.");
        var raw = TestPaths.SystemRoot + new string('a', 33_000);

        Assert.Null(PathNormalizationHelper.TryNormalize(raw, out var error));

        MessageAssert.Equal(
            MessageAssert.Message(MessageCode.InvalidPathFormat, raw, MessageAssert.Message(MessageCode.ReasonPathTooLong)),
            error!
        );
    }

    [Fact]
    internal void ElsewhereThoseCharactersAreOrdinaryNameCharacters()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows refuses these characters.");
        var raw = TestPaths.Combine("da<ta|?*:x");

        Assert.Equal(raw, PathNormalizationHelper.TryNormalize(raw, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("data", false)]
    [InlineData("data/file.txt", false)]
    [InlineData("da<ta", true)]
    [InlineData("da>ta", true)]
    [InlineData("da:ta", true)]
    [InlineData("da\"ta", true)]
    [InlineData("da|ta", true)]
    [InlineData("da?ta", true)]
    [InlineData("da*ta", true)]
    [InlineData("da\u001fta", true)]
    [InlineData("data/x\u0000", true)]
    internal void DetectsCharactersWindowsRefusesAfterTheRoot(string relative, bool expected)
    {
        var path = TestPaths.SystemRoot + relative.Replace('/', Separator);

        Assert.Equal(expected, PathNormalizationHelper.HasInvalidWindowsCharacters(path));
    }

    [Fact]
    internal void TheColonOfAWindowsDriveRootIsNotAnInvalidCharacter()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows paths have drive roots.");

        Assert.False(PathNormalizationHelper.HasInvalidWindowsCharacters(@"C:\data\file.txt"));
        Assert.True(PathNormalizationHelper.HasInvalidWindowsCharacters(@"C:\data\file.txt:stream"));
    }

    [Fact]
    internal void PathsCompareWithoutCaseExactlyWhereDefaultVolumesIgnoreCase()
    {
        var expected = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        Assert.Equal(expected, PathNormalizationHelper.PathComparer);
    }
}
