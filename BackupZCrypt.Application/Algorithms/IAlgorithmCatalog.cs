using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Application.Algorithms;

/// <summary>
/// The algorithms a new archive can be written with, as a front end offers them to the user.
/// </summary>
/// <remarks>
/// A value is listed exactly when the engine can write an archive with it, so a front end never
/// offers a choice the engine would then refuse. Every list holds each value once; the encryption
/// and key derivation lists are never empty and in identifier order, and the compression list holds
/// every <see cref="CompressionMode"/> in the order a front end shows them, led by the recommended
/// <see cref="CompressionMode.Automatic"/>.
/// </remarks>
public interface IAlgorithmCatalog
{
    /// <summary>
    /// Gets the ciphers chunks and manifests can be encrypted with.
    /// </summary>
    public IReadOnlyList<EncryptionAlgorithm> EncryptionAlgorithms { get; }

    /// <summary>
    /// Gets the functions the master key can be derived with.
    /// </summary>
    public IReadOnlyList<KeyDerivationAlgorithm> KeyDerivationAlgorithms { get; }

    /// <summary>
    /// Gets the compression modes chunks can be stored with: <see cref="CompressionMode.Automatic"/>,
    /// <see cref="CompressionMode.None"/>, and <see cref="CompressionMode.Full"/>, in that order.
    /// </summary>
    public IReadOnlyList<CompressionMode> CompressionModes { get; }
}
