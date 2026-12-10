using System.Collections.Concurrent;

using BackupZCrypt.Desktop.ViewModels;

namespace BackupZCrypt.TestUtilities.Desktop;

/// <summary>
/// A folder picker that answers with queued results, or with a cancelled pick when the queue is empty,
/// and records the dialog titles it was asked to show.
/// </summary>
internal sealed class FakeFilePickerService : IFilePickerService
{
    private readonly ConcurrentQueue<string?> results = new();

    private readonly ConcurrentQueue<string> titles = new();

    public IReadOnlyList<string> Titles => [.. this.titles];

    public void Enqueue(string? folderPath)
    {
        this.results.Enqueue(folderPath);
    }

    public Task<string?> PickFolderAsync(string title)
    {
        this.titles.Enqueue(title);
        return Task.FromResult(this.results.TryDequeue(out var path) ? path : null);
    }
}
