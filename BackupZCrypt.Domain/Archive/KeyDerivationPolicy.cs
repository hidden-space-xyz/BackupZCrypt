using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The cost parameters new archives derive their master key with, and the range of parameters an
/// archive may record for this version to derive its key.
/// </summary>
/// <remarks>
/// The manifest preamble authenticates the parameters and the master key depends on them, so a
/// rewritten parameter never weakens an archive: it only derives a key that fails authentication.
/// The floor keeps this version from ever deriving a key for, or updating, an archive below a sound
/// cost. The ceiling bounds the memory and time a crafted manifest can make opening it cost.
/// </remarks>
public static class KeyDerivationPolicy
{
    /// <summary>
    /// The Argon2id memory cost new archives use, in kibibytes (256 MiB). A large working set is what
    /// denies an attacker cheap massively parallel guessing on GPUs or custom hardware.
    /// </summary>
    public const int Argon2idMemorySize = 256 * 1024;

    /// <summary>
    /// The Argon2id time cost new archives use: the number of passes made over the memory.
    /// </summary>
    public const int Argon2idIterations = 4;

    /// <summary>
    /// The number of Argon2id lanes, the only one this version computes: libsodium derives a single
    /// lane and accepts no other value.
    /// </summary>
    public const int Argon2idParallelism = 1;

    /// <summary>
    /// The least Argon2id memory cost an archive may record, in kibibytes (64 MiB): the memory of
    /// RFC 9106's recommendation for memory-constrained environments, and above every minimum OWASP
    /// lists.
    /// </summary>
    public const int Argon2idMinimumMemorySize = 64 * 1024;

    /// <summary>
    /// The greatest Argon2id memory cost an archive may record, in kibibytes (2 GiB): the memory of
    /// RFC 9106's first recommendation.
    /// </summary>
    public const int Argon2idMaximumMemorySize = 2 * 1024 * 1024;

    /// <summary>
    /// The least Argon2id time cost an archive may record.
    /// </summary>
    public const int Argon2idMinimumIterations = 1;

    /// <summary>
    /// The greatest Argon2id time cost an archive may record. Together with
    /// <see cref="Argon2idMaximumMemorySize"/> it caps a derivation at 32 times the work of the
    /// default parameters.
    /// </summary>
    public const int Argon2idMaximumIterations = 16;

    /// <summary>
    /// Gets the cost parameters a new archive derives its master key with.
    /// </summary>
    /// <param name="algorithm">The key derivation function of the archive.</param>
    /// <returns>The parameters new archives record.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined key derivation function.</exception>
    public static KeyDerivationParameters GetDefault(KeyDerivationAlgorithm algorithm)
    {
        return algorithm switch
        {
            KeyDerivationAlgorithm.Argon2id => new(Argon2idMemorySize, Argon2idIterations, Argon2idParallelism),
            _ => throw new ArgumentOutOfRangeException(
                nameof(algorithm),
                algorithm,
                "Unknown key derivation algorithm."
            ),
        };
    }

    /// <summary>
    /// Determines whether this version derives keys with the given parameters: they lie within the
    /// floor and the ceiling of the function, and name a lane count it computes.
    /// </summary>
    /// <param name="algorithm">The key derivation function the archive names.</param>
    /// <param name="parameters">The cost parameters the archive records.</param>
    /// <returns>
    /// <see langword="true"/> when <paramref name="algorithm"/> is defined and accepts
    /// <paramref name="parameters"/>.
    /// </returns>
    public static bool IsAccepted(KeyDerivationAlgorithm algorithm, KeyDerivationParameters parameters)
    {
        return algorithm switch
        {
            KeyDerivationAlgorithm.Argon2id => parameters is
            {
                MemorySize: >= Argon2idMinimumMemorySize and <= Argon2idMaximumMemorySize,
                Iterations: >= Argon2idMinimumIterations and <= Argon2idMaximumIterations,
                Parallelism: Argon2idParallelism,
            },
            _ => false,
        };
    }
}
