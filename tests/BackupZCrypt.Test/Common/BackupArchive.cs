using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// Looks inside a backup folder the way a test needs to: the pack files it holds, the decrypted
/// manifest that says where each file's chunks are, and a way to damage exactly one stored chunk.
/// </summary>
internal static class BackupArchive
{
    /// <summary>
    /// Lists the pack files of a backup in a stable order, leaving out packs set aside by verification.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <returns>The full paths of the pack files, or none when the chunks directory does not exist.</returns>
    public static string[] PackFiles(string backupRoot)
    {
        var chunksDirectory = Path.Join(backupRoot, BackupConstants.ChunksDirectoryName);

        return Directory.Exists(chunksDirectory)
            ?
            [
                .. Directory
                    .GetFiles(chunksDirectory, "*" + BackupConstants.AppFileExtension)
                    .Order(StringComparer.Ordinal),
            ]
            : [];
    }

    /// <summary>
    /// Decrypts a backup's manifest with its password, through the production manifest service and
    /// key schedule.
    /// </summary>
    /// <param name="provider">The provider holding the real manifest service and key derivation and encryption strategies.</param>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="password">The password the backup was created with.</param>
    /// <returns>The decrypted manifest.</returns>
    public static async Task<ChunkManifestData> ReadManifestAsync(
        IServiceProvider provider,
        string backupRoot,
        string password
    )
    {
        var manifestService = provider.GetRequiredService<IManifestService>();
        var preamble = await manifestService.ReadChunkManifestPreambleAsync(backupRoot, CancellationToken.None);
        Assert.NotNull(preamble);

        using var keys = ArchiveKeys.Derive(
            password,
            preamble.MasterSalt,
            provider
                .GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>()
                .Resolve(preamble.KeyDerivation),
            preamble.KeyDerivationParameters,
            provider
                .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
                .Resolve(preamble.Algorithm),
            provider.GetRequiredService<IChunkHashStrategy>()
        );

        var manifest = manifestService.DecryptChunkManifest(preamble, keys.ManifestEncryptionKey);
        Assert.NotNull(manifest);

        return manifest;
    }

    /// <summary>
    /// Returns the path of the pack a chunk is stored in.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="chunk">The chunk's manifest reference.</param>
    /// <returns>The pack's full path.</returns>
    public static string PackOf(string backupRoot, ChunkManifestChunkRef chunk)
    {
        return BackupLayout.PackFilePath(Path.Join(backupRoot, BackupConstants.ChunksDirectoryName), chunk.Pack);
    }

    /// <summary>
    /// Flips one bit of a stored chunk inside its pack, so that chunk, and no other, fails authentication.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="chunk">The chunk's manifest reference.</param>
    /// <returns>The path of the pack that was changed.</returns>
    public static string DamageChunk(string backupRoot, ChunkManifestChunkRef chunk)
    {
        var pack = PackOf(backupRoot, chunk);
        var bytes = File.ReadAllBytes(pack);
        bytes[chunk.Offset + chunk.Length - 1] ^= 0x01;
        File.WriteAllBytes(pack, bytes);
        return pack;
    }
}
