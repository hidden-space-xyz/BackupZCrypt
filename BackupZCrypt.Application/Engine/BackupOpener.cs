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
    /// Opens an existing backup from its manifest or, when the manifest cannot be decrypted, from its
    /// mirror: reads the preamble, derives the keys, compares the key check value, and decrypts the
    /// document.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The password is normalized exactly as it was when the backup was created, so the same
    /// characters open it whichever Unicode form the keyboard, input method, or operating system
    /// produced. The keys are derived once for both files when their preambles name the same salt and
    /// algorithms, as they do unless one of them is damaged.
    /// </para>
    /// <para>
    /// A file whose key check value differs from the keys is never decrypted. When no file matches,
    /// the password is wrong; when one matches but no file decrypts, the manifest is damaged.
    /// </para>
    /// <para>
    /// The key schedule that opened the backup passes to the opened backup, which wipes it when
    /// disposed of; every other key schedule, and every one on a path that throws, is wiped before the
    /// method returns.
    /// </para>
    /// </remarks>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="password">The password as the user typed it.</param>
    /// <param name="missingManifestCode">The message reported when the folder holds no manifest.</param>
    /// <param name="wrongPasswordCode">The message reported when the password does not open it.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The opened backup, or the error explaining why it could not be opened.</returns>
    internal async Task<(OpenedBackup? Backup, LocalizableMessage? Error)> OpenAsync(
        string backupRoot,
        string password,
        MessageCode missingManifestCode,
        MessageCode wrongPasswordCode,
        CancellationToken cancellationToken
    )
    {
        var preambles = await manifestService
            .ReadChunkManifestPreamblesAsync(backupRoot, cancellationToken)
            .ConfigureAwait(false);

        if (preambles.Count is 0)
        {
            var kind = await manifestService
                .InspectManifestAsync(backupRoot, cancellationToken)
                .ConfigureAwait(false);

            return (
                null,
                new LocalizableMessage(
                    kind switch
                    {
                        ManifestKind.Missing or ManifestKind.PathNotFound or ManifestKind.NotADirectory =>
                            missingManifestCode,
                        ManifestKind.Unsupported => MessageCode.ManifestUnsupported,
                        ManifestKind.Encrypted or ManifestKind.Damaged => MessageCode.ManifestDamaged,
                        _ => MessageCode.ManifestDamaged,
                    }
                )
            );
        }

        ArchiveKeys? keys = null;
        ManifestPreamble? keyedPreamble = null;
        var passwordMatched = false;

        try
        {
            foreach (var preamble in preambles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (keyedPreamble is null || !SharesKeySchedule(keyedPreamble, preamble))
                {
                    keys?.Dispose();
                    keys = null;
                    keys = cipherFactory.DeriveKeys(
                        password,
                        preamble.MasterSalt,
                        preamble.KeyDerivation,
                        preamble.Algorithm
                    );
                    keyedPreamble = preamble;
                }

                if (!keys!.Matches(preamble.KeyCheck))
                {
                    continue;
                }

                passwordMatched = true;

                if (manifestService.DecryptChunkManifest(preamble, keys.ManifestEncryptionKey) is { } manifest)
                {
                    OpenedBackup opened = new(preamble, keys, manifest);
                    keys = null;
                    return (opened, null);
                }
            }
        }
        finally
        {
            keys?.Dispose();
        }

        return (
            null,
            new LocalizableMessage(passwordMatched ? MessageCode.ManifestDamaged : wrongPasswordCode)
        );
    }

    /// <summary>
    /// Determines whether two preambles derive the same keys from a password: they name the same
    /// cipher and key derivation function and record the same master salt.
    /// </summary>
    /// <param name="first">The preamble the keys were derived for.</param>
    /// <param name="second">The preamble to open next.</param>
    /// <returns><see langword="true"/> when the keys derived for one open the other.</returns>
    private static bool SharesKeySchedule(ManifestPreamble first, ManifestPreamble second)
    {
        return first.Algorithm == second.Algorithm
            && first.KeyDerivation == second.KeyDerivation
            && first.MasterSalt.AsSpan().SequenceEqual(second.MasterSalt);
    }
}
