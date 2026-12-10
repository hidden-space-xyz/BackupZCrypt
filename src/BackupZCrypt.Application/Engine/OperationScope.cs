using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// What the steps of one operation share so the expensive work is done once: the walk of the
/// source, made by validation and reused by the preview and the run, and the keys derived from the
/// password, derived by the preview and reused by the run.
/// </summary>
/// <remarks>
/// <para>
/// A scope lives for a single call of an operation, from validation to the end of the run, and is
/// disposed of when that call returns, which wipes the keys it holds. A call that stops to ask the
/// user to confirm a warning returns, so no key is held while the user reads the warning: the call
/// that follows the confirmation derives them again.
/// </para>
/// <para>
/// Keys are reused only for a manifest whose header names exactly the salt, key derivation function,
/// cost parameters, and cipher they were derived for, under the same password, which is precisely
/// when deriving them again would produce the same keys. The manifest itself is never reused: the
/// run reads and decrypts it again once it holds the backup's lock, so a backup another program
/// changed in between is seen as it now is.
/// </para>
/// </remarks>
internal sealed class OperationScope : IDisposable
{
    /// <summary>
    /// Guards what the scope holds.
    /// </summary>
    private readonly Lock gate = new();

    /// <summary>
    /// The normalized source path <see cref="snapshot"/> walked.
    /// </summary>
    private string? sourcePath;

    /// <summary>
    /// The walk of the source, or <see langword="null"/> before any step has walked it.
    /// </summary>
    private SourceSnapshot? snapshot;

    /// <summary>
    /// The keys a step derived, with what they were derived for.
    /// </summary>
    private DerivedKeys? keys;

    /// <summary>
    /// Whether the scope has been disposed of.
    /// </summary>
    private bool disposed;

    /// <summary>
    /// Remembers the walk of a source an earlier step made.
    /// </summary>
    /// <param name="normalizedSourcePath">The normalized source path that was walked.</param>
    /// <param name="sourceSnapshot">The walk.</param>
    internal void KeepSourceSnapshot(string normalizedSourcePath, SourceSnapshot sourceSnapshot)
    {
        ArgumentNullException.ThrowIfNull(normalizedSourcePath);
        ArgumentNullException.ThrowIfNull(sourceSnapshot);

        lock (this.gate)
        {
            this.sourcePath = normalizedSourcePath;
            this.snapshot = sourceSnapshot;
        }
    }

    /// <summary>
    /// Returns the walk of a source, walking it only when no step of the operation has walked it yet.
    /// </summary>
    /// <param name="directoryScanService">The service used to walk the source.</param>
    /// <param name="normalizedSourcePath">The normalized source path.</param>
    /// <param name="cancellationToken">A token to cancel the walk.</param>
    /// <returns>The walk, or <see langword="null"/> when the source folder does not exist.</returns>
    /// <exception cref="UnauthorizedAccessException">The source folder itself cannot be listed.</exception>
    /// <exception cref="IOException">The source folder itself cannot be opened.</exception>
    internal async Task<SourceSnapshot?> ScanSourceAsync(
        IDirectoryScanService directoryScanService,
        string normalizedSourcePath,
        CancellationToken cancellationToken
    )
    {
        lock (this.gate)
        {
            if (this.snapshot is not null && string.Equals(this.sourcePath, normalizedSourcePath, StringComparison.Ordinal))
            {
                return this.snapshot;
            }
        }

        var scanned = await SourceScanner
            .ScanAsync(directoryScanService, normalizedSourcePath, cancellationToken)
            .ConfigureAwait(false);

        if (scanned is not null)
        {
            this.KeepSourceSnapshot(normalizedSourcePath, scanned);
        }

        return scanned;
    }

    /// <summary>
    /// Returns the keys an earlier step derived for a manifest with this header and this password.
    /// </summary>
    /// <param name="preamble">The header of the manifest about to be opened.</param>
    /// <param name="password">The password the manifest is about to be opened with.</param>
    /// <returns>The keys, which the scope keeps owning, or <see langword="null"/> when none fit.</returns>
    internal ArchiveKeys? FindKeys(ManifestPreamble preamble, string password)
    {
        ArgumentNullException.ThrowIfNull(preamble);

        lock (this.gate)
        {
            return this.keys is { } kept && kept.Fits(preamble, password) ? kept.Keys : null;
        }
    }

    /// <summary>
    /// Takes ownership of keys a step derived, so a later step opening the same manifest with the same
    /// password does not derive them again. Keys kept earlier are wiped.
    /// </summary>
    /// <param name="preamble">The header of the manifest the keys opened.</param>
    /// <param name="password">The password the keys were derived from.</param>
    /// <param name="archiveKeys">The keys, which the scope now owns and wipes when it is disposed of.</param>
    internal void KeepKeys(ManifestPreamble preamble, string password, ArchiveKeys archiveKeys)
    {
        ArgumentNullException.ThrowIfNull(preamble);
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(archiveKeys);

        ArchiveKeys? toWipe = null;

        lock (this.gate)
        {
            if (this.disposed)
            {
                toWipe = archiveKeys;
            }
            else
            {
                if (!ReferenceEquals(this.keys?.Keys, archiveKeys))
                {
                    toWipe = this.keys?.Keys;
                }

                this.keys = new DerivedKeys(preamble, password, archiveKeys);
            }
        }

        toWipe?.Dispose();
    }

    /// <summary>
    /// Wipes the keys the scope holds and forgets the walk.
    /// </summary>
    public void Dispose()
    {
        DerivedKeys? held;

        lock (this.gate)
        {
            this.disposed = true;
            held = this.keys;
            this.keys = null;
            this.snapshot = null;
            this.sourcePath = null;
        }

        held?.Keys.Dispose();
    }

    /// <summary>
    /// Keys a step derived, with the manifest header and password they were derived for.
    /// </summary>
    /// <param name="Preamble">The header of the manifest the keys opened.</param>
    /// <param name="Password">The password the keys were derived from.</param>
    /// <param name="Keys">The keys.</param>
    private sealed record class DerivedKeys(ManifestPreamble Preamble, string Password, ArchiveKeys Keys)
    {
        /// <summary>
        /// Determines whether the keys are the ones a manifest with the given header and password
        /// derives: the same salt, key derivation function, cost parameters, cipher, and password.
        /// </summary>
        /// <param name="preamble">The header of the manifest.</param>
        /// <param name="password">The password.</param>
        /// <returns><see langword="true"/> when deriving again would produce these keys.</returns>
        public bool Fits(ManifestPreamble preamble, string password)
        {
            return string.Equals(this.Password, password, StringComparison.Ordinal)
                && this.Preamble.Algorithm == preamble.Algorithm
                && this.Preamble.KeyDerivation == preamble.KeyDerivation
                && this.Preamble.KeyDerivationParameters == preamble.KeyDerivationParameters
                && this.Preamble.MasterSalt.AsSpan().SequenceEqual(preamble.MasterSalt);
        }
    }
}
