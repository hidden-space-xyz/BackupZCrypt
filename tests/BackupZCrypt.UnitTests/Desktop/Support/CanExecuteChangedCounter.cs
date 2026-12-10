using System.Windows.Input;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Counts how often a command announces that its availability may have changed, which is what a bound
/// button listens to before asking the command again.
/// </summary>
internal sealed class CanExecuteChangedCounter
{
    private int count;

    /// <summary>
    /// Initializes a new instance of the <see cref="CanExecuteChangedCounter"/> class.
    /// </summary>
    /// <param name="command">The command whose notifications are counted.</param>
    public CanExecuteChangedCounter(ICommand command)
    {
        command.CanExecuteChanged += (_, _) => Interlocked.Increment(ref this.count);
    }

    /// <summary>
    /// Gets how many notifications were raised so far.
    /// </summary>
    public int Count => Volatile.Read(ref this.count);

    /// <summary>
    /// Forgets the notifications counted so far.
    /// </summary>
    public void Reset()
    {
        Volatile.Write(ref this.count, 0);
    }
}
