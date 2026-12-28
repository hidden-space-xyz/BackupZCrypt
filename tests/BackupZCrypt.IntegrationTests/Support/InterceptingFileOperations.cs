using System.Collections.Concurrent;

using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// A decorator of the real file service that records every call and runs the rules a test adds
/// before passing the call on, so a test can fail, cancel, or observe a precise file operation of a
/// real backup run.
/// </summary>
/// <param name="inner">The real file service every call is passed on to.</param>
internal sealed class InterceptingFileOperations(IFileOperationsService inner) : IFileOperationsService
{
    private readonly ConcurrentQueue<FileCall> calls = new();

    private readonly ConcurrentQueue<Rule> rules = new();

    internal IReadOnlyList<FileCall> Calls => [.. this.calls];

    internal Func<string, Stream, Stream>? ReadStreamWrapper { get; set; }

    internal void When(Func<FileCall, bool> match, Action<FileCall> action, bool once = false)
    {
        this.rules.Enqueue(new Rule(match, action, once));
    }

    internal void Fail(Func<FileCall, bool> match, Func<Exception> exception, bool once = false)
    {
        this.When(match, _ => throw exception(), once);
    }

    internal void ClearRules()
    {
        this.rules.Clear();
    }

    internal void ClearCalls()
    {
        this.calls.Clear();
    }

    internal string[] PathsOf(string operation, string under)
    {
        return
        [
            .. this.Calls
                .Where(call => call.Operation == operation && IsUnder(call.Path, under))
                .Select(static call => call.Path)
                .Order(StringComparer.Ordinal),
        ];
    }

    internal static bool IsUnder(string path, string directory)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public async Task<string[]> GetFilesAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        this.Intercept(nameof(this.GetFilesAsync), directoryPath);
        return await inner.GetFilesAsync(directoryPath, cancellationToken);
    }

    public IReadOnlyList<string> GetDirectoryEntryNames(string directoryPath)
    {
        this.Intercept(nameof(this.GetDirectoryEntryNames), directoryPath);
        return inner.GetDirectoryEntryNames(directoryPath);
    }

    public bool DirectoryExists(string directoryPath)
    {
        this.Intercept(nameof(this.DirectoryExists), directoryPath);
        return inner.DirectoryExists(directoryPath);
    }

    public bool FileExists(string filePath)
    {
        this.Intercept(nameof(this.FileExists), filePath);
        return inner.FileExists(filePath);
    }

    public bool IsReparsePoint(string path)
    {
        this.Intercept(nameof(this.IsReparsePoint), path);
        return inner.IsReparsePoint(path);
    }

    public bool IsOpenToOtherUsers(string directoryPath)
    {
        this.Intercept(nameof(this.IsOpenToOtherUsers), directoryPath);
        return inner.IsOpenToOtherUsers(directoryPath);
    }

    public async Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        this.Intercept(nameof(this.CreateDirectoryAsync), directoryPath);
        await inner.CreateDirectoryAsync(directoryPath, cancellationToken);
    }

    public async Task CreatePrivateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        this.Intercept(nameof(this.CreatePrivateDirectoryAsync), directoryPath);
        await inner.CreatePrivateDirectoryAsync(directoryPath, cancellationToken);
    }

    public void DeleteEmptyDirectory(string directoryPath)
    {
        this.Intercept(nameof(this.DeleteEmptyDirectory), directoryPath);
        inner.DeleteEmptyDirectory(directoryPath);
    }

    public void DeleteFile(string filePath)
    {
        this.Intercept(nameof(this.DeleteFile), filePath);
        inner.DeleteFile(filePath);
    }

    public void MoveFile(string sourcePath, string destinationPath)
    {
        this.Intercept(nameof(this.MoveFile), sourcePath);
        inner.MoveFile(sourcePath, destinationPath);
    }

    public long GetFileSize(string filePath)
    {
        this.Intercept(nameof(this.GetFileSize), filePath);
        return inner.GetFileSize(filePath);
    }

    public Stream OpenReadStream(string filePath, int bufferSize)
    {
        this.Intercept(nameof(this.OpenReadStream), filePath);
        var stream = inner.OpenReadStream(filePath, bufferSize);
        return this.ReadStreamWrapper is { } wrap ? wrap(filePath, stream) : stream;
    }

    public IRandomAccessFile OpenRandomAccess(string filePath)
    {
        this.Intercept(nameof(this.OpenRandomAccess), filePath);
        return inner.OpenRandomAccess(filePath);
    }

    public async Task WriteFileAtomicallyAsync(
        string finalPath,
        Func<Stream, CancellationToken, Task> writer,
        WriteDurability durability,
        int? unixMode = null,
        CancellationToken cancellationToken = default
    )
    {
        this.Intercept(nameof(this.WriteFileAtomicallyAsync), finalPath);
        await inner.WriteFileAtomicallyAsync(finalPath, writer, durability, unixMode, cancellationToken);
    }

    public async Task<byte[]> ReadAllBytesBoundedAsync(
        string filePath,
        int maximumBytes,
        CancellationToken cancellationToken = default
    )
    {
        this.Intercept(nameof(this.ReadAllBytesBoundedAsync), filePath);
        return await inner.ReadAllBytesBoundedAsync(filePath, maximumBytes, cancellationToken);
    }

    private void Intercept(string operation, string path)
    {
        var call = new FileCall(operation, path);
        this.calls.Enqueue(call);

        foreach (var rule in this.rules)
        {
            if (rule.Match(call) && rule.TryClaim())
            {
                rule.Action(call);
            }
        }
    }

    /// <summary>
    /// An action a test wants run before the calls it chooses are passed on.
    /// </summary>
    /// <param name="match">Chooses the calls the rule applies to.</param>
    /// <param name="action">Runs before a chosen call is passed on, and can fail the call by throwing.</param>
    /// <param name="once">Whether the rule applies to the first chosen call only.</param>
    private sealed class Rule(Func<FileCall, bool> match, Action<FileCall> action, bool once)
    {
        private int fired;

        public Func<FileCall, bool> Match { get; } = match;

        public Action<FileCall> Action { get; } = action;

        public bool TryClaim()
        {
            return !once || Interlocked.Exchange(ref this.fired, 1) is 0;
        }
    }
}

/// <summary>
/// One call made through <see cref="InterceptingFileOperations"/>.
/// </summary>
/// <param name="Operation">The name of the file service method.</param>
/// <param name="Path">The path the call names first.</param>
internal sealed record class FileCall(string Operation, string Path);
