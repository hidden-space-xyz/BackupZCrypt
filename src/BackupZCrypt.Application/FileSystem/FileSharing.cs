namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// Recognizes the failure to open a file that another program holds, which goes away on its own once
/// that program lets the file go, among every other input/output error.
/// </summary>
public static class FileSharing
{
    /// <summary>
    /// The Windows HRESULT raised when another process holds the file open without sharing it.
    /// </summary>
    private const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>
    /// The Windows HRESULT raised when another process holds a lock on a region of the file.
    /// </summary>
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>
    /// The Linux error number for a file that is locked, which .NET surfaces as the exception's HRESULT.
    /// </summary>
    private const int LinuxWouldBlock = 11;

    /// <summary>
    /// The macOS error number for a file that is locked, which .NET surfaces as the exception's HRESULT.
    /// </summary>
    private const int MacWouldBlock = 35;

    /// <summary>
    /// Determines whether an operation on a file failed because another program holds the file.
    /// </summary>
    /// <param name="exception">The exception the operation failed with.</param>
    /// <returns><see langword="true"/> when the file is in use; <see langword="false"/> for any other failure.</returns>
    public static bool IsViolation(Exception exception)
    {
        return exception
            is IOException { HResult: SharingViolation or LockViolation or LinuxWouldBlock or MacWouldBlock };
    }
}
