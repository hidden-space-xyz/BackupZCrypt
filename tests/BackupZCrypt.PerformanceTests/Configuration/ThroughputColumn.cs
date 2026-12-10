using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace BackupZCrypt.PerformanceTests.Configuration;

/// <summary>
/// A summary column giving the payload bytes a benchmark processes per second of its mean time, in
/// MiB/s, for the classes that declare their bytes with <see cref="ThroughputAttribute"/>. A
/// throughput reads at a glance against disk and network speeds, where a mean time of a fixed-size
/// operation does not.
/// </summary>
internal sealed class ThroughputColumn : IColumn
{
    /// <summary>
    /// The number of bytes in a mebibyte.
    /// </summary>
    private const double BytesPerMebibyte = 1024 * 1024;

    /// <summary>
    /// The number of nanoseconds in a second, the unit BenchmarkDotNet reports times in.
    /// </summary>
    private const double NanosecondsPerSecond = 1_000_000_000;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThroughputColumn"/> class.
    /// </summary>
    private ThroughputColumn()
    {
    }

    /// <summary>
    /// Gets the single instance of the column.
    /// </summary>
    public static ThroughputColumn Instance { get; } = new();

    /// <inheritdoc/>
    public string Id => nameof(ThroughputColumn);

    /// <inheritdoc/>
    public string ColumnName => "Throughput (MiB/s)";

    /// <inheritdoc/>
    public bool AlwaysShow => true;

    /// <inheritdoc/>
    public ColumnCategory Category => ColumnCategory.Custom;

    /// <inheritdoc/>
    public int PriorityInCategory => 0;

    /// <inheritdoc/>
    public bool IsNumeric => true;

    /// <inheritdoc/>
    public UnitType UnitType => UnitType.Dimensionless;

    /// <inheritdoc/>
    public string Legend => "Payload bytes processed per second of mean time, in mebibytes per second";

    /// <inheritdoc/>
    public string GetValue(Summary summary, BenchmarkCase benchmarkCase)
    {
        return this.GetValue(summary, benchmarkCase, SummaryStyle.Default);
    }

    /// <inheritdoc/>
    public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(style);

        var bytes = ThroughputAttribute.BytesFor(benchmarkCase);
        var meanNanoseconds = summary[benchmarkCase]?.ResultStatistics?.Mean;

        if (bytes is null || meanNanoseconds is not > 0)
        {
            return "-";
        }

        var mebibytesPerSecond = bytes.Value / BytesPerMebibyte / (meanNanoseconds.Value / NanosecondsPerSecond);

        return mebibytesPerSecond.ToString("N1", style.CultureInfo);
    }

    /// <inheritdoc/>
    public bool IsAvailable(Summary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return summary.BenchmarksCases.Any(static benchmarkCase => ThroughputAttribute.BytesFor(benchmarkCase) is not null);
    }

    /// <inheritdoc/>
    public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase)
    {
        return false;
    }
}
