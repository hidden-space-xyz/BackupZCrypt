using BackupZCrypt.Desktop.ViewModels;

namespace BackupZCrypt.TestUtilities.Desktop;

/// <summary>
/// A clipboard that records what was copied, and whether it was marked sensitive, instead of touching the
/// system clipboard.
/// </summary>
internal sealed class FakeClipboardService : IClipboardService
{
    private readonly Lock gate = new();

    private readonly List<(string Text, bool IsSensitive)> writes = [];

    public Exception? Failure { get; set; }

    public IReadOnlyList<(string Text, bool IsSensitive)> Writes
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.writes];
            }
        }
    }

    public Task SetTextAsync(string text)
    {
        return this.RecordAsync(text, isSensitive: false);
    }

    public Task SetSensitiveTextAsync(string text)
    {
        return this.RecordAsync(text, isSensitive: true);
    }

    private Task RecordAsync(string text, bool isSensitive)
    {
        if (this.Failure is not null)
        {
            return Task.FromException(this.Failure);
        }

        lock (this.gate)
        {
            this.writes.Add((text, isSensitive));
        }

        return Task.CompletedTask;
    }
}
