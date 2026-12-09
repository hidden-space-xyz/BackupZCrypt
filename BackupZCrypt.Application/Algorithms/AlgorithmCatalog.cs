using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Application.Algorithms;

/// <summary>
/// Lists the algorithms the strategy registries hold, and every compression mode, which the one
/// registered compressor serves.
/// </summary>
/// <remarks>
/// Built from the same registries the engine resolves strategies through, so an algorithm is offered
/// exactly when the engine can write it.
/// </remarks>
internal sealed class AlgorithmCatalog : IAlgorithmCatalog
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AlgorithmCatalog"/> class.
    /// </summary>
    /// <param name="encryptionStrategies">The registered encryption strategies.</param>
    /// <param name="keyDerivationStrategies">The registered key derivation strategies.</param>
    public AlgorithmCatalog(
        IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> encryptionStrategies,
        IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy> keyDerivationStrategies
    )
    {
        ArgumentNullException.ThrowIfNull(encryptionStrategies);
        ArgumentNullException.ThrowIfNull(keyDerivationStrategies);

        this.EncryptionAlgorithms = encryptionStrategies.Ids;
        this.KeyDerivationAlgorithms = keyDerivationStrategies.Ids;
        this.CompressionModes = Array.AsReadOnly<CompressionMode>(
            [CompressionMode.Automatic, CompressionMode.None, CompressionMode.Full]
        );
    }

    /// <inheritdoc/>
    public IReadOnlyList<EncryptionAlgorithm> EncryptionAlgorithms { get; }

    /// <inheritdoc/>
    public IReadOnlyList<KeyDerivationAlgorithm> KeyDerivationAlgorithms { get; }

    /// <inheritdoc/>
    public IReadOnlyList<CompressionMode> CompressionModes { get; }
}
