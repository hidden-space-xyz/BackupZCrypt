using BackupZCrypt.Application.Common;

namespace BackupZCrypt.UnitTests.Application.Common;

/// <summary>
/// Tests for <see cref="PathSample"/>.
/// </summary>
public sealed class PathSampleTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(40, true)]
    internal void NamesTheFirstFivePathsAndRecordsWhetherMoreWereLeftOut(int count, bool truncated)
    {
        var paths = Enumerable.Range(0, count).Select(static index => "file" + index).ToList();

        var sample = PathSample.Of(paths);

        Assert.Equal(paths.Take(5), sample.Paths);
        Assert.Equal(truncated, sample.IsTruncated);
    }

    [Fact]
    internal void ReadsNoMoreThanSixPathsOfAnEndlessSequence()
    {
        var read = 0;

        var sample = PathSample.Of(Endless());

        Assert.Equal(["p0", "p1", "p2", "p3", "p4"], sample.Paths);
        Assert.True(sample.IsTruncated);
        Assert.Equal(6, read);

        IEnumerable<string> Endless()
        {
            for (var index = 0; ; index++)
            {
                read++;
                yield return "p" + index;
            }
        }
    }

    [Fact]
    internal void RejectsAMissingSequence()
    {
        _ = Assert.Throws<ArgumentNullException>(() => PathSample.Of(null!));
    }

    [Fact]
    internal void SamplesOfTheSamePathsAreEqualWithEqualHashCodes()
    {
        var first = PathSample.Of(["a", "b"]);
        var second = PathSample.Of(new List<string> { "a", "b" });

        Assert.True(first.Equals(second));
        Assert.True(first.Equals((object)second));
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Theory]
    [InlineData("b|a")]
    [InlineData("A|b")]
    [InlineData("a")]
    [InlineData("a|b|c|d|e|f")]
    internal void SamplesThatNameOtherPathsOrOrderAreNotEqual(string other)
    {
        var sample = PathSample.Of(["a", "b"]);

        Assert.False(sample.Equals(PathSample.Of(other.Split('|'))));
    }

    [Fact]
    internal void ATruncatedSampleDiffersFromOneNamingTheSamePaths()
    {
        var exact = PathSample.Of(["1", "2", "3", "4", "5"]);
        var truncated = PathSample.Of(["1", "2", "3", "4", "5", "6"]);

        Assert.Equal(exact.Paths, truncated.Paths);
        Assert.False(exact.Equals(truncated));
    }

    [Fact]
    internal void ASampleIsNeverEqualToNullOrAnotherType()
    {
        var sample = PathSample.Of(["a"]);

        Assert.False(sample.Equals(null));
        Assert.False(sample.Equals((object?)null));
        Assert.False(sample.Equals((object)"a"));
    }
}
