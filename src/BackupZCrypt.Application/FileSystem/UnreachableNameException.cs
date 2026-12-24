namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// The exception recorded for a folder whose path does not reach it, as <see cref="HostFileName.IsReachable"/>
/// tells, so its contents cannot be listed.
/// </summary>
public sealed class UnreachableNameException : IOException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnreachableNameException"/> class.
    /// </summary>
    public UnreachableNameException()
        : base("The system cannot open an entry with this name.")
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UnreachableNameException"/> class with a message.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    public UnreachableNameException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UnreachableNameException"/> class with a message and
    /// the exception that caused it.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public UnreachableNameException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
