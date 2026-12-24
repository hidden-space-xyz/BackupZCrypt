using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Fakes;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Records the progress real operations report and checks that it starts at zero, keeps the same
/// totals throughout, and reaches them.
/// </summary>
public sealed class ProgressTests
{
    [Fact]
    internal async Task CreateAndRestoreOfOneLargeFileReportSteadilyRisingProgressThatEndsAtTheTotals()
    {
        using var workspace = new BackupWorkspace();
        var length = BackupConstants.MaximumChunkSize + (128 * 1024);
        _ = workspace.WriteSource("large.bin", DeterministicData.RandomBytes(length, 120));
        var creating = new RecordingProgress<BackupStatus>();
        var restoring = new RecordingProgress<BackupStatus>();

        _ = (await workspace.CreateAsync(progress: creating)).Completed();
        _ = (await workspace.RestoreAsync(progress: restoring)).Completed();

        Assert.Multiple(
            () => AssertSteadilyRising(creating.Reports, 1, length),
            () => AssertSteadilyRising(restoring.Reports, 1, length)
        );
    }

    [Fact]
    internal async Task VerifyReportsEveryFileOnceAndEveryDistinctChunkOnce()
    {
        using var workspace = new BackupWorkspace();
        var shared = DeterministicData.RandomBytes(10_000, 121);
        _ = workspace.WriteSource("a.bin", shared);
        _ = workspace.WriteSource("b.bin", shared);
        _ = workspace.WriteSource("c.txt", DeterministicData.CompressibleBytes(5_000, 122));
        _ = workspace.WriteSource("empty.txt", []);
        _ = (await workspace.CreateAsync()).Completed();
        var verifying = new RecordingProgress<BackupStatus>();

        var verified = (await workspace.VerifyAsync(progress: verifying)).Completed();

        Assert.Multiple(
            () => Assert.Equal(25_000, verified.TotalBytes),
            () => AssertReachesTotals(verifying.Reports, 4, 15_000)
        );
    }

    [Fact]
    internal async Task UpdateReportsProgressOverTheFilesItRewritesOnly()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("same-1.txt", DeterministicData.CompressibleBytes(30_000, 123));
        _ = workspace.WriteSource("same-2.txt", DeterministicData.CompressibleBytes(30_000, 124));
        _ = workspace.WriteSource("changed.txt", DeterministicData.CompressibleBytes(3_000, 125));
        _ = (await workspace.CreateAsync()).Completed();
        _ = workspace.WriteSource("changed.txt", DeterministicData.CompressibleBytes(8_000, 126));
        var updating = new RecordingProgress<BackupStatus>();

        _ = (await workspace.UpdateAsync(progress: updating)).Completed();

        AssertSteadilyRising(updating.Reports, 1, 8_000);
    }

    [Fact]
    internal async Task CreateAndRestoreOfManyFilesReachTheirTotalsFromAStartAtZero()
    {
        using var workspace = new BackupWorkspace();
        long total = 0;

        for (var index = 0; index < 40; index++)
        {
            var content = DeterministicData.CompressibleBytes(1_000 * (index + 1), 130 + index);
            total += content.Length;
            _ = workspace.WriteSource($"files/{index:D2}.txt", content);
        }

        var creating = new RecordingProgress<BackupStatus>();
        var restoring = new RecordingProgress<BackupStatus>();

        _ = (await workspace.CreateAsync(progress: creating)).Completed();
        _ = (await workspace.RestoreAsync(progress: restoring)).Completed();

        Assert.Multiple(
            () => AssertReachesTotals(creating.Reports, 40, total),
            () => AssertReachesTotals(restoring.Reports, 40, total)
        );
    }

    private static void AssertSteadilyRising(IReadOnlyList<BackupStatus> reports, int files, long bytes)
    {
        AssertReachesTotals(reports, files, bytes);
        Assert.Equal((files, files, bytes, bytes), Describe(reports[^1]));

        for (var index = 1; index < reports.Count; index++)
        {
            Assert.True(
                reports[index].ProcessedFiles >= reports[index - 1].ProcessedFiles
                    && reports[index].ProcessedBytes >= reports[index - 1].ProcessedBytes
                    && reports[index].Elapsed >= reports[index - 1].Elapsed,
                $"Report {index} went backwards: {reports[index - 1]} then {reports[index]}."
            );
        }
    }

    private static void AssertReachesTotals(IReadOnlyList<BackupStatus> reports, int files, long bytes)
    {
        Assert.NotEmpty(reports);
        Assert.Multiple(
            () => Assert.Equal((0, files, 0L, bytes), Describe(reports[0])),
            () => Assert.Equal(TimeSpan.Zero, reports[0].Elapsed),
            () => Assert.All(reports, report => Assert.Equal((files, bytes), (report.TotalFiles, report.TotalBytes))),
            () => Assert.Contains((files, files, bytes, bytes), reports.Select(Describe))
        );
    }

    private static (int ProcessedFiles, int TotalFiles, long ProcessedBytes, long TotalBytes) Describe(BackupStatus status)
    {
        return (status.ProcessedFiles, status.TotalFiles, status.ProcessedBytes, status.TotalBytes);
    }
}
