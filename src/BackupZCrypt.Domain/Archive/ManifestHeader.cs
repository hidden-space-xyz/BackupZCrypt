using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The algorithm and compression metadata shared by every entry in a backup manifest.
/// </summary>
/// <param name="EncryptionAlgorithm">The encryption algorithm used for the backup.</param>
/// <param name="KeyDerivationAlgorithm">The key derivation algorithm used for the backup.</param>
/// <param name="KeyDerivationParameters">The cost parameters the master key is derived with.</param>
/// <param name="Compression">The compression mode new chunks of the backup are written with.</param>
public sealed record class ManifestHeader(
    EncryptionAlgorithm EncryptionAlgorithm,
    KeyDerivationAlgorithm KeyDerivationAlgorithm,
    KeyDerivationParameters KeyDerivationParameters,
    CompressionMode Compression
);
