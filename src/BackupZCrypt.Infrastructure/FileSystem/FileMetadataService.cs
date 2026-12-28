using BackupZCrypt.Application.FileSystem;

using Microsoft.Win32.SafeHandles;

namespace BackupZCrypt.Infrastructure.FileSystem;

/// <summary>
/// File-system implementation of <see cref="IFileMetadataService"/> backed by <see cref="System.IO"/>.
/// </summary>
internal sealed class FileMetadataService : IFileMetadataService
{
    /// <summary>
    /// Reads the length, modification time, and attributes of a file. The hidden flag is recorded only
    /// on Windows, where it is a real attribute rather than a reflection of a leading dot, and the
    /// permission bits only on Unix. A corrupt modification time is read as <see cref="ModificationTime.Unknown"/>.
    /// </summary>
    /// <param name="filePath">The path of the file to inspect.</param>
    /// <returns>The file's metadata.</returns>
    public FileMetadata GetFileMetadata(string filePath)
    {
        var info = new FileInfo(filePath);
        var attributes = info.Attributes;

        return new FileMetadata(
            info.Length,
            ModificationTime.Read(info),
            attributes.HasFlag(FileAttributes.ReadOnly),
            OperatingSystem.IsWindows() && attributes.HasFlag(FileAttributes.Hidden),
            OperatingSystem.IsWindows() ? null : (int)File.GetUnixFileMode(filePath)
        );
    }

    /// <summary>
    /// Applies the recorded modification time first and the attributes afterwards, all through the open
    /// handle of the file, because a path could lead to another file by then. On Unix the permission bits
    /// take precedence over the read-only flag, which they already express.
    /// </summary>
    /// <param name="file">The <see cref="FileStream"/> the restored file is written with.</param>
    /// <param name="lastWriteTimeUtc">The modification time to apply, or <see langword="null"/>.</param>
    /// <param name="isReadOnly">Whether to mark the file read-only, or <see langword="null"/>.</param>
    /// <param name="isHidden">Whether to mark the file hidden, or <see langword="null"/>.</param>
    /// <param name="unixMode">The Unix permission bits to apply, or <see langword="null"/>.</param>
    /// <exception cref="InvalidCastException"><paramref name="file"/> is not a <see cref="FileStream"/>.</exception>
    public void ApplyFileMetadata(
        Stream file,
        DateTime? lastWriteTimeUtc,
        bool? isReadOnly,
        bool? isHidden,
        int? unixMode
    )
    {
        var handle = ((FileStream)file).SafeFileHandle;

        if (lastWriteTimeUtc is { } lastWrite)
        {
            File.SetLastWriteTimeUtc(handle, DateTime.SpecifyKind(lastWrite, DateTimeKind.Utc));
        }

        if (!OperatingSystem.IsWindows())
        {
            if (unixMode is { } mode)
            {
                File.SetUnixFileMode(handle, (UnixFileMode)mode & (UnixFileMode)0x1FF);
            }
            else if (isReadOnly is true)
            {
                File.SetUnixFileMode(
                    handle,
                    File.GetUnixFileMode(handle)
                        & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)
                );
            }

            return;
        }

        ApplyRecordedFlags(handle, isReadOnly, isHidden);
    }

    /// <summary>
    /// Writes the recorded hidden and read-only flags to a file's attributes, touching them only when
    /// a recorded flag differs from what the file already carries.
    /// </summary>
    /// <param name="handle">The open handle of the restored file.</param>
    /// <param name="isReadOnly">Whether the file should be read-only, or <see langword="null"/> to keep it.</param>
    /// <param name="isHidden">Whether the file should be hidden, or <see langword="null"/> to keep it.</param>
    private static void ApplyRecordedFlags(SafeFileHandle handle, bool? isReadOnly, bool? isHidden)
    {
        var attributes = File.GetAttributes(handle);
        var updated = WithRecordedFlags(attributes, isReadOnly, isHidden);

        if (updated != attributes)
        {
            File.SetAttributes(handle, updated);
        }
    }

    /// <summary>
    /// Sets or clears the hidden and read-only flags that were recorded, leaving every other
    /// attribute, and any flag that was not recorded, as it is.
    /// </summary>
    /// <param name="attributes">The file's current attributes.</param>
    /// <param name="isReadOnly">Whether the file should be read-only, or <see langword="null"/> to keep it.</param>
    /// <param name="isHidden">Whether the file should be hidden, or <see langword="null"/> to keep it.</param>
    /// <returns>The attributes to apply.</returns>
    private static FileAttributes WithRecordedFlags(FileAttributes attributes, bool? isReadOnly, bool? isHidden)
    {
        var updated = attributes;

        if (isHidden is { } hidden)
        {
            updated = hidden ? updated | FileAttributes.Hidden : updated & ~FileAttributes.Hidden;
        }

        if (isReadOnly is { } readOnly)
        {
            updated = readOnly ? updated | FileAttributes.ReadOnly : updated & ~FileAttributes.ReadOnly;
        }

        return updated;
    }
}
