using System.Collections.Concurrent;

using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.TestUtilities.Fakes;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// A thread-safe file system held in memory behind the file-system ports, with hooks that make a chosen
/// operation fail or wait, so engine and validation code can be driven through every failure path without
/// touching the disk.
/// </summary>
internal sealed class InMemoryFileSystem : IFileOperationsService, IDirectoryScanService, IFileMetadataService
{
    internal static readonly DateTime DefaultWriteTime = new(2024, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private readonly Lock gate = new();

    private readonly Dictionary<string, FileNode> files = new(StringComparer.Ordinal);

    private readonly HashSet<string> directories = new(StringComparer.Ordinal);

    private readonly HashSet<string> reparsePoints = new(StringComparer.Ordinal);

    private readonly HashSet<string> inaccessible = new(StringComparer.Ordinal);

    private readonly HashSet<string> openToOtherUsers = new(StringComparer.Ordinal);

    private readonly HashSet<string> createdPrivate = new(StringComparer.Ordinal);

    private readonly ConcurrentQueue<(FileOperation Operation, string Path)> log = new();

    private readonly ConcurrentQueue<(string Path, WriteDurability Durability)> writes = new();

    private readonly ConcurrentQueue<MemoryRandomAccessFile> randomAccessFiles = new();

    public Func<FileOperation, string, Exception?>? Fault { get; set; }

    public Func<long, int, Exception?>? ReadFault { get; set; }

    public Func<string, Task>? BeforePublish { get; set; }

    public IReadOnlyList<(FileOperation Operation, string Path)> Log => [.. this.log];

    public IReadOnlyList<(string Path, WriteDurability Durability)> Writes => [.. this.writes];

    public IReadOnlyList<MemoryRandomAccessFile> RandomAccessFiles => [.. this.randomAccessFiles];

    public IReadOnlyList<string> DirectoriesCreatedPrivate
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.createdPrivate.Order(StringComparer.Ordinal)];
            }
        }
    }

    public static string Normalize(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    public string AddDirectory(string path)
    {
        var normalized = Normalize(path);

        lock (this.gate)
        {
            _ = this.AddDirectoryLocked(normalized);
        }

        return normalized;
    }

    public string AddFile(string path, byte[] content, DateTime? lastWriteTimeUtc = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        var normalized = Normalize(path);

        lock (this.gate)
        {
            _ = this.AddDirectoryLocked(Path.GetDirectoryName(normalized)!);
            this.files[normalized] = new FileNode([.. content], lastWriteTimeUtc ?? DefaultWriteTime);
        }

        return normalized;
    }

    public void SetAttributes(string path, bool isReadOnly, bool isHidden, int? unixMode)
    {
        lock (this.gate)
        {
            var node = this.files[Normalize(path)];
            node.IsReadOnly = isReadOnly;
            node.IsHidden = isHidden;
            node.UnixMode = unixMode;
        }
    }

    public void MarkReparsePoint(string path)
    {
        lock (this.gate)
        {
            _ = this.reparsePoints.Add(Normalize(path));
        }
    }

    public void MarkInaccessible(string path)
    {
        lock (this.gate)
        {
            _ = this.inaccessible.Add(Normalize(path));
        }
    }

    public void MarkOpenToOtherUsers(string path)
    {
        lock (this.gate)
        {
            _ = this.openToOtherUsers.Add(Normalize(path));
        }
    }

    public byte[] ReadFile(string path)
    {
        lock (this.gate)
        {
            return [.. this.files[Normalize(path)].Content];
        }
    }

    public void WriteFile(string path, byte[] content)
    {
        lock (this.gate)
        {
            this.files[Normalize(path)].Content = [.. content];
        }
    }

    public FileMetadata MetadataOf(string path)
    {
        lock (this.gate)
        {
            return this.files[Normalize(path)].ToMetadata();
        }
    }

    public IReadOnlyList<string> FileNamesIn(string directoryPath)
    {
        var normalized = Normalize(directoryPath);

        lock (this.gate)
        {
            return
            [
                .. this.files.Keys
                    .Where(file => string.Equals(Path.GetDirectoryName(file), normalized, StringComparison.Ordinal))
                    .Select(static file => Path.GetFileName(file))
                    .Order(StringComparer.Ordinal),
            ];
        }
    }

    public int CountOf(FileOperation operation, string path)
    {
        var normalized = Normalize(path);
        return this.log.Count(entry => entry.Operation == operation && string.Equals(entry.Path, normalized, StringComparison.Ordinal));
    }

    public int CountOf(FileOperation operation)
    {
        return this.log.Count(entry => entry.Operation == operation);
    }

    public Task<string[]> GetFilesAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = this.Record(FileOperation.ListFiles, directoryPath);

        lock (this.gate)
        {
            if (!this.directories.Contains(normalized))
            {
                throw new DirectoryNotFoundException(normalized);
            }

            var prefix = normalized + Path.DirectorySeparatorChar;

            return Task.FromResult<string[]>(
                [
                    .. this.files.Keys
                        .Where(file => file.StartsWith(prefix, StringComparison.Ordinal) && !this.reparsePoints.Contains(file))
                        .Order(StringComparer.Ordinal),
                ]
            );
        }
    }

    public IReadOnlyList<string> GetDirectoryEntryNames(string directoryPath)
    {
        var normalized = this.Record(FileOperation.List, directoryPath);

        lock (this.gate)
        {
            if (!this.directories.Contains(normalized))
            {
                throw new DirectoryNotFoundException(normalized);
            }

            if (this.inaccessible.Contains(normalized))
            {
                throw new UnauthorizedAccessException(normalized);
            }

            return [.. this.ChildrenLocked(normalized).Select(static child => Path.GetFileName(child.Path))];
        }
    }

    public bool DirectoryExists(string directoryPath)
    {
        if (string.IsNullOrEmpty(directoryPath))
        {
            return false;
        }

        var normalized = this.Record(FileOperation.Probe, directoryPath);

        lock (this.gate)
        {
            return this.directories.Contains(normalized);
        }
    }

    public bool FileExists(string filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return false;
        }

        var normalized = this.Record(FileOperation.Probe, filePath);

        lock (this.gate)
        {
            return this.files.ContainsKey(normalized);
        }
    }

    public bool IsReparsePoint(string path)
    {
        var normalized = this.Record(FileOperation.Probe, path);

        lock (this.gate)
        {
            return this.reparsePoints.Contains(normalized);
        }
    }

    public bool IsOpenToOtherUsers(string directoryPath)
    {
        var normalized = this.Record(FileOperation.Probe, directoryPath);

        lock (this.gate)
        {
            return this.openToOtherUsers.Contains(normalized);
        }
    }

    public Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        _ = this.CreateDirectory(directoryPath, cancellationToken);
        return Task.CompletedTask;
    }

    public Task CreatePrivateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        var created = this.CreateDirectory(directoryPath, cancellationToken);

        lock (this.gate)
        {
            this.createdPrivate.UnionWith(created);
        }

        return Task.CompletedTask;
    }

    public void DeleteEmptyDirectory(string directoryPath)
    {
        var normalized = this.Record(FileOperation.DeleteDirectory, directoryPath);

        lock (this.gate)
        {
            if (!this.directories.Contains(normalized))
            {
                throw new DirectoryNotFoundException(normalized);
            }

            if (this.ChildrenLocked(normalized).Count > 0)
            {
                throw new IOException("The directory is not empty.");
            }

            _ = this.directories.Remove(normalized);
        }
    }

    public void DeleteFile(string filePath)
    {
        var normalized = this.Record(FileOperation.DeleteFile, filePath);

        lock (this.gate)
        {
            _ = this.files.Remove(normalized);
        }
    }

    public void MoveFile(string sourcePath, string destinationPath)
    {
        var source = this.Record(FileOperation.MoveFile, sourcePath);
        var destination = Normalize(destinationPath);

        lock (this.gate)
        {
            if (!this.files.Remove(source, out var node))
            {
                throw new FileNotFoundException(source);
            }

            this.files[destination] = node;
        }
    }

    public long GetFileSize(string filePath)
    {
        return this.Node(FileOperation.GetSize, filePath).Content.LongLength;
    }

    public Stream OpenReadStream(string filePath, int bufferSize)
    {
        return new MemoryStream(this.Node(FileOperation.OpenRead, filePath).Content, writable: false);
    }

    public IRandomAccessFile OpenRandomAccess(string filePath)
    {
        var file = new MemoryRandomAccessFile(this.Node(FileOperation.OpenRandomAccess, filePath).Content, this.ReadFault);
        this.randomAccessFiles.Enqueue(file);
        return file;
    }

    public async Task WriteFileAtomicallyAsync(
        string finalPath,
        Func<Stream, CancellationToken, Task> writer,
        WriteDurability durability,
        int? unixMode = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(writer);

        var normalized = this.Record(FileOperation.Write, finalPath);
        this.writes.Enqueue((normalized, durability));

        lock (this.gate)
        {
            if (!this.directories.Contains(Path.GetDirectoryName(normalized)!))
            {
                throw new DirectoryNotFoundException(normalized);
            }
        }

        using var stream = new UnpublishedFileStream(normalized, unixMode);
        await writer(stream, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (this.BeforePublish is { } beforePublish)
        {
            await beforePublish(normalized);
        }

        lock (this.gate)
        {
            stream.Node.Content = stream.ToArray();
            this.files[normalized] = stream.Node;
        }
    }

    public Task<byte[]> ReadAllBytesBoundedAsync(
        string filePath,
        int maximumBytes,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var content = this.Node(FileOperation.ReadAll, filePath).Content;

        return content.Length > maximumBytes
            ? throw new InvalidDataException("The file is longer than allowed.")
            : Task.FromResult<byte[]>([.. content]);
    }

    public Task<DirectoryScan> ScanDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = this.Record(FileOperation.Scan, directoryPath);

        lock (this.gate)
        {
            if (!this.directories.Contains(root))
            {
                throw new DirectoryNotFoundException(root);
            }

            if (this.inaccessible.Contains(root))
            {
                throw new UnauthorizedAccessException(root);
            }

            List<ScannedFile> scannedFiles = [];
            List<string> emptyDirectories = [];
            List<InaccessibleDirectory> inaccessibleDirectories = [];
            List<string> skippedLinks = [];
            var pending = new Stack<string>([root]);

            while (pending.TryPop(out var directory))
            {
                var kept = 0;

                foreach (var (path, isDirectory) in this.ChildrenLocked(directory))
                {
                    if (this.reparsePoints.Contains(path))
                    {
                        skippedLinks.Add(path);
                    }
                    else if (isDirectory && this.inaccessible.Contains(path))
                    {
                        inaccessibleDirectories.Add(new InaccessibleDirectory(path, new UnauthorizedAccessException(path)));
                        kept++;
                    }
                    else if (isDirectory)
                    {
                        pending.Push(path);
                        kept++;
                    }
                    else
                    {
                        var node = this.files[path];
                        scannedFiles.Add(new ScannedFile(path, node.Content.LongLength, node.LastWriteTimeUtc));
                        kept++;
                    }
                }

                if (kept is 0 && !string.Equals(directory, root, StringComparison.Ordinal))
                {
                    emptyDirectories.Add(directory);
                }
            }

            return Task.FromResult(new DirectoryScan(scannedFiles, emptyDirectories, inaccessibleDirectories, skippedLinks));
        }
    }

    public FileMetadata GetFileMetadata(string filePath)
    {
        var node = this.Node(FileOperation.GetMetadata, filePath);

        lock (this.gate)
        {
            return node.ToMetadata();
        }
    }

    public void ApplyFileMetadata(
        Stream file,
        DateTime? lastWriteTimeUtc,
        bool? isReadOnly,
        bool? isHidden,
        int? unixMode
    )
    {
        var unpublished = (UnpublishedFileStream)file;
        _ = this.Record(FileOperation.ApplyMetadata, unpublished.FinalPath);

        var node = unpublished.Node;
        node.LastWriteTimeUtc = lastWriteTimeUtc ?? node.LastWriteTimeUtc;
        node.IsReadOnly = isReadOnly ?? node.IsReadOnly;
        node.IsHidden = isHidden ?? node.IsHidden;
        node.UnixMode = unixMode ?? node.UnixMode;
    }

    private string Record(FileOperation operation, string path)
    {
        var normalized = Normalize(path);
        this.log.Enqueue((operation, normalized));

        if (this.Fault?.Invoke(operation, normalized) is { } exception)
        {
            throw exception;
        }

        return normalized;
    }

    private FileNode Node(FileOperation operation, string path)
    {
        var normalized = this.Record(operation, path);

        lock (this.gate)
        {
            return this.files.TryGetValue(normalized, out var node) ? node : throw new FileNotFoundException(normalized);
        }
    }

    private List<string> CreateDirectory(string directoryPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = this.Record(FileOperation.CreateDirectory, directoryPath);

        lock (this.gate)
        {
            return this.files.ContainsKey(normalized)
                ? throw new IOException("A file exists at " + normalized)
                : this.AddDirectoryLocked(normalized);
        }
    }

    private List<string> AddDirectoryLocked(string normalized)
    {
        List<string> added = [];

        for (
            var current = normalized;
            current is not null && this.directories.Add(current);
            current = Path.GetDirectoryName(current)
        )
        {
            added.Add(current);
        }

        return added;
    }

    private List<(string Path, bool IsDirectory)> ChildrenLocked(string directory)
    {
        return this.directories
            .Where(path => string.Equals(Path.GetDirectoryName(path), directory, StringComparison.Ordinal))
            .Select(static path => (Path: path, IsDirectory: true))
            .Concat(
                this.files.Keys
                    .Where(path => string.Equals(Path.GetDirectoryName(path), directory, StringComparison.Ordinal))
                    .Select(static path => (Path: path, IsDirectory: false))
            )
            .OrderBy(static child => child.Path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// A file held in memory, with its content and metadata.
    /// </summary>
    /// <param name="content">The content of the file.</param>
    /// <param name="lastWriteTimeUtc">The time the file was last written, in UTC.</param>
    private sealed class FileNode(byte[] content, DateTime lastWriteTimeUtc)
    {
        public byte[] Content { get; set; } = content;

        public DateTime LastWriteTimeUtc { get; set; } = lastWriteTimeUtc;

        public bool IsReadOnly { get; set; }

        public bool IsHidden { get; set; }

        public int? UnixMode { get; set; }

        public FileMetadata ToMetadata()
        {
            return new FileMetadata(this.Content.LongLength, this.LastWriteTimeUtc, this.IsReadOnly, this.IsHidden, this.UnixMode);
        }
    }

    /// <summary>
    /// The stream a file is written with before it is published, carrying the metadata it will have.
    /// </summary>
    /// <param name="finalPath">The normalized path the file is published at.</param>
    /// <param name="unixMode">The Unix permission bits the file is created with, if any.</param>
    private sealed class UnpublishedFileStream(string finalPath, int? unixMode) : MemoryStream
    {
        public string FinalPath { get; } = finalPath;

        public FileNode Node { get; } = new([], DefaultWriteTime) { UnixMode = unixMode };
    }
}
