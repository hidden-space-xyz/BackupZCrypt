namespace BackupZCrypt.TestUtilities.Fakes;

/// <summary>
/// A thread-safe progress sink that records every report synchronously, in arrival order, unlike
/// <see cref="Progress{T}"/>, which posts reports asynchronously and so cannot be asserted on reliably.
/// </summary>
/// <typeparam name="T">The progress value type.</typeparam>
public sealed class RecordingProgress<T> : IProgress<T>
{
    private readonly Lock gate = new();

    private readonly List<T> reports = [];

    /// <summary>
    /// Gets a copy of the reports received so far.
    /// </summary>
    public IReadOnlyList<T> Reports
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.reports];
            }
        }
    }

    /// <inheritdoc />
    public void Report(T value)
    {
        lock (this.gate)
        {
            this.reports.Add(value);
        }
    }
}
