namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// When an atomic write flushes a file to the storage device before it is renamed into place, which is
/// what keeps a crash or power loss from leaving it empty or garbled.
/// </summary>
public enum WriteDurability
{
    /// <summary>
    /// Every file is flushed, so once the write completes the file survives a power loss.
    /// </summary>
    Always,

    /// <summary>
    /// Only a file that replaces an existing one is flushed, so the old contents are never lost, while
    /// a power loss can leave a new file empty.
    /// </summary>
    WhenReplacing,
}
