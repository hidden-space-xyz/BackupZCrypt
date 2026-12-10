using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// An algorithm catalog with fixed contents, so the options a page offers do not depend on which
/// strategies the production graph registers.
/// </summary>
/// <param name="encryptionAlgorithms">The encryption algorithms offered, in order.</param>
/// <param name="keyDerivationAlgorithms">The key-derivation algorithms offered, in order.</param>
/// <param name="compressionModes">The compression modes offered, in order.</param>
internal sealed class TestAlgorithmCatalog(
    IReadOnlyList<EncryptionAlgorithm> encryptionAlgorithms,
    IReadOnlyList<KeyDerivationAlgorithm> keyDerivationAlgorithms,
    IReadOnlyList<CompressionMode> compressionModes
) : IAlgorithmCatalog
{
    /// <summary>
    /// Gets a catalog that offers every algorithm, in the order the production catalog lists them.
    /// </summary>
    public static TestAlgorithmCatalog Complete { get; } = new(
        [EncryptionAlgorithm.Aegis256, EncryptionAlgorithm.XChaCha20Poly1305],
        [KeyDerivationAlgorithm.Argon2id, KeyDerivationAlgorithm.Scrypt],
        [CompressionMode.Automatic, CompressionMode.None, CompressionMode.Full]
    );

    /// <inheritdoc />
    public IReadOnlyList<EncryptionAlgorithm> EncryptionAlgorithms { get; } = encryptionAlgorithms;

    /// <inheritdoc />
    public IReadOnlyList<KeyDerivationAlgorithm> KeyDerivationAlgorithms { get; } = keyDerivationAlgorithms;

    /// <inheritdoc />
    public IReadOnlyList<CompressionMode> CompressionModes { get; } = compressionModes;
}
