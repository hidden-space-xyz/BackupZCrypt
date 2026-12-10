using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The pack files a reader keeps open between chunks, so the chunks of one pack are read through a
/// single handle instead of each opening, measuring, and closing the pack again.
/// </summary>
/// <remarks>
/// <para>
/// A pack is found under its own name or, once verification has set it aside, under that name with
/// <see cref="BackupConstants.QuarantineExtension"/>, and its length is measured once when it is
/// opened. A pack stays open while any read uses it; once none does, it is kept among the most
/// recently used idle packs, up to a fixed number, and the least recently used one beyond that is
/// closed, so a run over thousands of packs never holds more than a few dozen handles.
/// </para>
/// <para>
/// A pack that cannot be opened is not remembered: the next read of one of its chunks tries again,
/// as reading without the cache would.
/// </para>
/// </remarks>
/// <param name="fileOperationsService">The service pack files are opened with.</param>
/// <param name="chunksDirectory">The directory holding the pack files.</param>
/// <param name="idleCapacity">The number of packs no read uses that stay open.</param>
internal sealed class PackFileCache(
    IFileOperationsService fileOperationsService,
    string chunksDirectory,
    int idleCapacity
) : IDisposable
{
    /// <summary>
    /// Guards the open packs and the idle list.
    /// </summary>
    private readonly Lock gate = new();

    /// <summary>
    /// The open packs, keyed by pack name.
    /// </summary>
    private readonly Dictionary<string, OpenPack> open = new(StringComparer.Ordinal);

    /// <summary>
    /// The open packs no read uses, least recently used first.
    /// </summary>
    private readonly LinkedList<OpenPack> idle = [];

    /// <summary>
    /// Whether the cache has been disposed of.
    /// </summary>
    private bool disposed;

    /// <summary>
    /// Gets the number of packs currently open.
    /// </summary>
    internal int OpenCount
    {
        get
        {
            lock (this.gate)
            {
                return this.open.Count;
            }
        }
    }

    /// <summary>
    /// Returns the open pack of the given name, opening it if it is not open yet.
    /// </summary>
    /// <param name="packName">The pack's name.</param>
    /// <returns>A lease on the open pack, which the caller disposes of once its read is done.</returns>
    /// <exception cref="MissingChunkException">Neither the pack nor a set-aside copy of it exists.</exception>
    /// <exception cref="ObjectDisposedException">The cache has been disposed of.</exception>
    internal PackLease Acquire(string packName)
    {
        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);

            if (this.open.TryGetValue(packName, out var existing))
            {
                return this.Lease(existing);
            }
        }

        var opened = this.Open(packName);

        lock (this.gate)
        {
            if (!this.disposed && !this.open.ContainsKey(packName))
            {
                this.open.Add(packName, opened);
                return this.Lease(opened);
            }

            if (!this.disposed)
            {
                opened.File.Dispose();
                return this.Lease(this.open[packName]);
            }
        }

        opened.File.Dispose();
        throw new ObjectDisposedException(nameof(PackFileCache));
    }

    /// <summary>
    /// Closes every pack no read uses and marks the cache disposed of; a pack still in use is closed
    /// once its last read is done.
    /// </summary>
    public void Dispose()
    {
        List<OpenPack> closing;

        lock (this.gate)
        {
            this.disposed = true;
            closing = [.. this.idle];

            foreach (var pack in closing)
            {
                _ = this.open.Remove(pack.Name);
            }

            this.idle.Clear();
        }

        foreach (var pack in closing)
        {
            pack.File.Dispose();
        }
    }

    /// <summary>
    /// Opens a pack under its own name or, failing that, under the name verification set it aside
    /// with.
    /// </summary>
    /// <param name="packName">The pack's name.</param>
    /// <returns>The open pack, not yet in the cache.</returns>
    /// <exception cref="MissingChunkException">Neither the pack nor a set-aside copy of it exists.</exception>
    private OpenPack Open(string packName)
    {
        var packPath = BackupLayout.PackFilePath(chunksDirectory, packName);
        var quarantinedPath = packPath + BackupConstants.QuarantineExtension;
        var readPath =
            fileOperationsService.FileExists(packPath) ? packPath
            : fileOperationsService.FileExists(quarantinedPath) ? quarantinedPath
            : throw new MissingChunkException();

        return new OpenPack(packName, fileOperationsService.OpenRandomAccess(readPath));
    }

    /// <summary>
    /// Counts one more read of an open pack and takes it off the idle list. Call it holding the gate.
    /// </summary>
    /// <param name="pack">The open pack.</param>
    /// <returns>The lease on the pack.</returns>
    private PackLease Lease(OpenPack pack)
    {
        pack.Users++;

        if (pack.IdleNode is { } node)
        {
            this.idle.Remove(node);
            pack.IdleNode = null;
        }

        return new PackLease(this, pack);
    }

    /// <summary>
    /// Counts one read of a pack done, keeping the pack open among the idle ones once no read uses it
    /// and closing the least recently used idle pack beyond the capacity.
    /// </summary>
    /// <param name="pack">The pack the read used.</param>
    private void Release(OpenPack pack)
    {
        OpenPack? closing = null;

        lock (this.gate)
        {
            pack.Users--;

            if (pack.Users > 0)
            {
                return;
            }

            if (this.disposed)
            {
                closing = pack;
                _ = this.open.Remove(pack.Name);
            }
            else
            {
                pack.IdleNode = this.idle.AddLast(pack);

                if (this.idle.Count > idleCapacity)
                {
                    closing = this.idle.First!.Value;
                    this.idle.RemoveFirst();
                    closing.IdleNode = null;
                    _ = this.open.Remove(closing.Name);
                }
            }
        }

        closing?.File.Dispose();
    }

    /// <summary>
    /// A read's use of an open pack, given back when disposed of.
    /// </summary>
    /// <param name="cache">The cache the pack belongs to.</param>
    /// <param name="pack">The open pack.</param>
    internal sealed class PackLease(PackFileCache cache, OpenPack pack) : IDisposable
    {
        /// <summary>
        /// Whether the lease has been given back.
        /// </summary>
        private int released;

        /// <summary>
        /// Gets the open pack file.
        /// </summary>
        public IRandomAccessFile File => pack.File;

        /// <summary>
        /// Gets the length of the pack file, measured once when it was opened.
        /// </summary>
        public long Length => pack.Length;

        /// <summary>
        /// Gives the pack back to the cache. Disposing of the lease again does nothing.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref this.released, 1) is 0)
            {
                cache.Release(pack);
            }
        }
    }

    /// <summary>
    /// A pack file the cache holds open.
    /// </summary>
    /// <param name="name">The pack's name.</param>
    /// <param name="file">The open file.</param>
    internal sealed class OpenPack(string name, IRandomAccessFile file)
    {
        /// <summary>
        /// Gets the pack's name.
        /// </summary>
        public string Name { get; } = name;

        /// <summary>
        /// Gets the open file.
        /// </summary>
        public IRandomAccessFile File { get; } = file;

        /// <summary>
        /// Gets the length of the file when it was opened.
        /// </summary>
        public long Length { get; } = file.Length;

        /// <summary>
        /// Gets or sets the number of reads using the pack. Change it holding the cache's gate.
        /// </summary>
        public int Users { get; set; }

        /// <summary>
        /// Gets or sets the pack's place in the idle list, or <see langword="null"/> while it is in use.
        /// </summary>
        public LinkedListNode<OpenPack>? IdleNode { get; set; }
    }
}
