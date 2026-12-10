using System.Collections.Concurrent;
using System.ComponentModel;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Records the names of the properties an object announces as changed, in the order announced, from
/// whichever thread raises them.
/// </summary>
internal sealed class PropertyChangedRecorder
{
    private readonly ConcurrentQueue<string?> names = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="PropertyChangedRecorder"/> class.
    /// </summary>
    /// <param name="source">The object whose notifications are recorded.</param>
    public PropertyChangedRecorder(INotifyPropertyChanged source)
    {
        source.PropertyChanged += (_, e) => this.names.Enqueue(e.PropertyName);
    }

    /// <summary>
    /// Gets the names recorded so far.
    /// </summary>
    public IReadOnlyList<string?> Names => [.. this.names];

    /// <summary>
    /// Forgets the names recorded so far.
    /// </summary>
    public void Clear()
    {
        this.names.Clear();
    }
}
