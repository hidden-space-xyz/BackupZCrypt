using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Opens the existing backup an update, restore, verify, or preview works on, and explains why a
/// folder cannot be opened when it cannot.
/// </summary>
/// <param name="manifestService">The service used to read and decrypt the manifest.</param>
/// <param name="cipherFactory">The factory of the key schedule a backup is opened with.</param>
internal sealed class BackupOpener(
    IManifestService manifestService,
    ArchiveCipherFactory cipherFactory
)
{
    /// <summary>
    /// Opens an existing backup: reads its preamble, derives its keys, and decrypts its manifest.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The password is normalized exactly as it was when the backup was created, so the same
    /// characters open it whichever Unicode form the keyboard, input method, or operating system
    /// produced. The manifest is always read and decrypted afresh.
    /// </para>
    /// <para>
    /// Without a scope, the key schedule derived here passes to the opened backup, which wipes it when
    /// disposed of. With one, keys an earlier step of the same operation derived for this very header
    /// and password are used instead of deriving them again, and keys derived here pass to the scope,
    /// which wipes them when the operation ends. On every path that opens nothing, an exception
    /// included, keys derived here are wiped before the method returns.
    /// </para>
    /// </remarks>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="password">The password as the user typed it.</param>
    /// <param name="missingManifestCode">The message reported when the folder holds no manifest.</param>
    /// <param name="wrongPasswordCode">The message reported when the password does not open it.</param>
    /// <param name="scope">The scope of the operation the backup is opened for, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The opened backup, or the error explaining why it could not be opened.</returns>
    internal async Task<(OpenedBackup? Backup, LocalizableMessage? Error)> OpenAsync(
        string backupRoot,
        string password,
        MessageCode missingManifestCode,
        MessageCode wrongPasswordCode,
        OperationScope? scope,
        CancellationToken cancellationToken
    )
    {
        ManifestPreamble? preamble;

        try
        {
            preamble = await manifestService
                .ReadChunkManifestPreambleAsync(backupRoot, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, new LocalizableMessage(MessageCode.ManifestUnreadableFormat, FailureReason.From(exception)));
        }

        if (preamble is null)
        {
            var kind = await manifestService
                .InspectManifestAsync(backupRoot, cancellationToken)
                .ConfigureAwait(false);

            return (
                null,
                kind switch
                {
                    ManifestKind.Missing or ManifestKind.PathNotFound or ManifestKind.NotADirectory =>
                        new LocalizableMessage(missingManifestCode),
                    ManifestKind.Unsupported => new LocalizableMessage(MessageCode.ManifestUnsupported),
                    ManifestKind.Unreadable => new LocalizableMessage(
                        MessageCode.ManifestUnreadableFormat,
                        new LocalizableMessage(MessageCode.ReasonFileInUse)
                    ),
                    _ => new LocalizableMessage(MessageCode.ManifestDamaged),
                }
            );
        }

        cancellationToken.ThrowIfCancellationRequested();

        var keys = scope?.FindKeys(preamble, password);
        var derived = keys is null;

        keys ??= cipherFactory.DeriveKeys(
            password,
            preamble.MasterSalt,
            preamble.KeyDerivation,
            preamble.KeyDerivationParameters,
            preamble.Algorithm
        );
        ChunkManifestData? manifest;

        try
        {
            manifest = manifestService.DecryptChunkManifest(preamble, keys.ManifestEncryptionKey);
        }
        catch
        {
            if (derived)
            {
                keys.Dispose();
            }

            throw;
        }

        if (manifest is null)
        {
            if (derived)
            {
                keys.Dispose();
            }

            return (null, new LocalizableMessage(wrongPasswordCode));
        }

        if (derived && scope is not null)
        {
            scope.KeepKeys(preamble, password, keys);
            derived = false;
        }

        return (new OpenedBackup(preamble, keys, manifest, ownsKeys: derived), null);
    }
}
