using System.Security.Cryptography;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Translates the exception behind a per-file or per-folder failure into a language-neutral reason,
/// so the user reads why a file was skipped in their own language instead of a raw system message.
/// </summary>
internal static class FailureReason
{
    /// <summary>
    /// The Windows HRESULT for <c>ERROR_DISK_FULL</c>, raised when there is not enough space on the disk.
    /// </summary>
    private const int DiskFull = unchecked((int)0x80070070);

    /// <summary>
    /// The Windows HRESULT for <c>ERROR_HANDLE_DISK_FULL</c>, raised when the disk is full.
    /// </summary>
    private const int HandleDiskFull = unchecked((int)0x80070027);

    /// <summary>
    /// The Unix error number for a full device, which .NET surfaces as the exception's HRESULT.
    /// </summary>
    private const int NoSpaceLeftOnDevice = 28;

    /// <summary>
    /// Maps an exception to the reason shown next to the affected path.
    /// </summary>
    /// <param name="exception">The exception that stopped the file or folder from being processed.</param>
    /// <returns>The localizable reason.</returns>
    internal static LocalizableMessage From(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            MissingChunkException => new LocalizableMessage(MessageCode.ReasonChunkMissing),
            UnauthorizedAccessException => new LocalizableMessage(MessageCode.ReasonAccessDenied),
            FileNotFoundException or DirectoryNotFoundException => new LocalizableMessage(
                MessageCode.ReasonFileNotFound
            ),
            PathTooLongException => new LocalizableMessage(MessageCode.ReasonPathTooLong),
            UnreachableNameException => new LocalizableMessage(MessageCode.ReasonNameNotSupported),
            CryptographicException or InvalidDataException => new LocalizableMessage(
                MessageCode.ReasonDataCorrupted
            ),
            IOException when FileSharing.IsViolation(exception) => new LocalizableMessage(
                MessageCode.ReasonFileInUse
            ),
            IOException { HResult: DiskFull or HandleDiskFull or NoSpaceLeftOnDevice } =>
                new LocalizableMessage(MessageCode.ReasonDiskFull),
            _ => new LocalizableMessage(MessageCode.ReasonIoErrorFormat, exception.Message),
        };
    }
}
