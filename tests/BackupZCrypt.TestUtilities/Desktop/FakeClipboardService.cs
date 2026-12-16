using BackupZCrypt.Desktop.ViewModels;

namespace BackupZCrypt.TestUtilities.Desktop;

/// <summary>
/// A clipboard that records the secrets copied to it instead of touching the system clipboard.
/// </summary>
internal sealed class FakeClipboardService : IClipboardService
{
    private readonly Lock gate = new();

    private readonly List<string> writes = [];

    public IReadOnlyList<string> Writes
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.writes];
            }
        }
    }

    public Task SetSensitiveTextAsync(string text)
    {
        lock (this.gate)
        {
            this.writes.Add(text);
        }

        return Task.CompletedTask;
    }
}
