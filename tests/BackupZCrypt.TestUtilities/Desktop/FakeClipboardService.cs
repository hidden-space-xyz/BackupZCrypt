using BackupZCrypt.Desktop.ViewModels;

namespace BackupZCrypt.TestUtilities.Desktop;

/// <summary>
/// A clipboard that records the secrets copied to it instead of touching the system clipboard, and that a test
/// can make busy so that nothing can be copied to it.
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

    public bool IsBusy { get; set; }

    public Task<bool> SetSensitiveTextAsync(string text)
    {
        if (this.IsBusy)
        {
            return Task.FromResult(false);
        }

        lock (this.gate)
        {
            this.writes.Add(text);
        }

        return Task.FromResult(true);
    }
}
