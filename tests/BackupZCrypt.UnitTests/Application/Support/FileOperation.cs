namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// The operations of <see cref="InMemoryFileSystem"/> a test can make fail.
/// </summary>
internal enum FileOperation
{
    Probe,
    List,
    ListFiles,
    Scan,
    CreateDirectory,
    DeleteDirectory,
    DeleteFile,
    MoveFile,
    GetSize,
    OpenRead,
    OpenRandomAccess,
    Write,
    ReadAll,
    GetMetadata,
    ApplyMetadata,
}
