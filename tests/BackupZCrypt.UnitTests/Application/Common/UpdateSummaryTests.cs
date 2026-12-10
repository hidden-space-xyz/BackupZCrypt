using BackupZCrypt.Application.Common;

namespace BackupZCrypt.UnitTests.Application.Common;

/// <summary>
/// Tests for <see cref="UpdateSummary"/>.
/// </summary>
public sealed class UpdateSummaryTests
{
    [Theory]
    [InlineData(-1, 0, "unchangedFiles")]
    [InlineData(0, -1, "removedFiles")]
    internal void RejectsANegativeCount(int unchangedFiles, int removedFiles, string parameter)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => new UpdateSummary(unchangedFiles, removedFiles));

        Assert.Equal(parameter, exception.ParamName);
    }
}
