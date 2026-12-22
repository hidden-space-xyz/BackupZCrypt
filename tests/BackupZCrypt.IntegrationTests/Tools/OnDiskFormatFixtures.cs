using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.TestUtilities.Repository;

namespace BackupZCrypt.IntegrationTests.Tools;

/// <summary>
/// One committed fixture archive: the directory it lives in and the algorithms it was written with.
/// </summary>
/// <param name="Name">The directory name under <c>TestData/OnDiskFormatArchives</c>.</param>
/// <param name="Encryption">The cipher the archive was written with.</param>
/// <param name="KeyDerivation">The key derivation function the archive was written with.</param>
/// <param name="Compression">The compression mode the archive was written with.</param>
internal sealed record class OnDiskFormatFixture(
    string Name,
    EncryptionAlgorithm Encryption,
    KeyDerivationAlgorithm KeyDerivation,
    CompressionMode Compression
);

/// <summary>
/// The single definition of what the committed on-disk format archives hold, shared by the generator
/// that writes them and the tests that open them, so the two cannot drift apart and quietly agree on a
/// format that changed.
/// </summary>
internal static class OnDiskFormatFixtures
{
    internal const string Password = "Correct-Horse-Battery-Staple-42";

    internal static readonly OnDiskFormatFixture[] All =
    [
        new("aegis256-argon2-none", EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
        new("xchacha20poly1305-argon2-full", EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Argon2id, CompressionMode.Full),
        new("aegis256-argon2-automatic", EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.Automatic),
        new(
            "xchacha20poly1305-scrypt-automatic",
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Scrypt,
            CompressionMode.Automatic
        ),
    ];

    /// <summary>
    /// The source tree every fixture was created from: a nested folder, two files with identical
    /// content so deduplication is pinned, a repetitive log that compresses, and a photo whose extension
    /// keeps it uncompressed in automatic mode, so the fixtures written in that mode hold both kinds of
    /// chunk.
    /// </summary>
    internal static readonly (string RelativePath, string Content)[] SourceTree =
    [
        ("root.txt", "root file contents"),
        ("docs/notes.md", "# notes\nsecond line\n"),
        ("docs/sub/deep.txt", "deep file contents"),
        ("duplicate.txt", "root file contents"),
        ("repetitive.log", string.Concat(Enumerable.Repeat("the same line over and over\n", 64))),
        ("photo.jpg", string.Concat(Enumerable.Repeat("not really a photo\n", 64))),
    ];

    internal static string RepositoryRoot =>
        Path.Join(RepositoryLayout.TestsPath, "BackupZCrypt.IntegrationTests", "TestData", "OnDiskFormatArchives");

    internal static string DeployedRoot => Path.Join(AppContext.BaseDirectory, "TestData", "OnDiskFormatArchives");

    internal static long SourceTreeBytes => SourceTree.Sum(static file => (long)Encoding.UTF8.GetByteCount(file.Content));

    internal static OnDiskFormatFixture Named(string name)
    {
        return All.Single(fixture => fixture.Name == name);
    }

    internal static void WriteSourceTree(string directoryPath)
    {
        foreach (var (relativePath, content) in SourceTree)
        {
            var path = Path.Join(directoryPath, relativePath);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }
    }

    internal static void CopyDeployed(OnDiskFormatFixture fixture, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        var sourceRoot = Path.Join(DeployedRoot, fixture.Name);

        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            var target = Path.Join(destinationPath, Path.GetRelativePath(sourceRoot, file));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
