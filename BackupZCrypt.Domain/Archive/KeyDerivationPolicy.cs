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
    /// The number of Argon2id lanes every archive derives its master key with. It is fixed by the
    /// format rather than recorded in the archive, because libsodium derives a single lane and accepts
    /// no other value.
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
    /// The Scrypt memory cost new archives use, in kibibytes (256 MiB): the cost parameter N of 2^18,
    /// the same memory <see cref="Argon2idMemorySize"/> gives Argon2id.
    /// </summary>
    public const int ScryptMemorySize = 256 * 1024;

    /// <summary>
    /// The Scrypt time cost new archives use: the parallelization parameter p. libsodium computes the
    /// p lanes one after another over the same memory, so each lane repeats the memory-hard mix and
    /// adds its time without adding memory.
    /// </summary>
    public const int ScryptIterations = 1;

    /// <summary>
    /// The Scrypt block size parameter r every archive derives its master key with. It is fixed by the
    /// format rather than recorded in the archive: at 8, each of the N blocks Scrypt fills is
    /// 128 × r bytes, one kibibyte, so the memory cost an archive records in kibibytes is the cost
    /// parameter N itself.
    /// </summary>
    public const int ScryptBlockSize = 8;

    /// <summary>
    /// The length in bytes Scrypt receives the master salt padded to with zero bytes: libsodium takes
    /// a 32-byte Scrypt salt, twice <see cref="EncryptionConstants.SaltSize"/>. It is fixed by the
    /// format, because the padded salt is what the master key depends on.
    /// </summary>
    public const int ScryptSaltSize = 32;

    /// <summary>
    /// The least Scrypt memory cost an archive may record, in kibibytes (128 MiB): the cost parameter
    /// N of 2^17 OWASP lists as the minimum for Scrypt with a parallelization of 1.
    /// </summary>
    public const int ScryptMinimumMemorySize = 128 * 1024;

    /// <summary>
    /// The greatest Scrypt memory cost an archive may record, in kibibytes (2 GiB): the cost parameter
    /// N of 2^21, the same ceiling <see cref="Argon2idMaximumMemorySize"/> sets for Argon2id.
    /// </summary>
    public const int ScryptMaximumMemorySize = 2 * 1024 * 1024;

    /// <summary>
    /// The least Scrypt time cost an archive may record.
    /// </summary>
    public const int ScryptMinimumIterations = 1;

    /// <summary>
    /// The greatest Scrypt time cost an archive may record. Together with
    /// <see cref="ScryptMaximumMemorySize"/> it caps a derivation at 32 times the work of the default
    /// parameters.
    /// </summary>
    public const int ScryptMaximumIterations = 4;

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
            KeyDerivationAlgorithm.Argon2id => new(Argon2idMemorySize, Argon2idIterations),
            KeyDerivationAlgorithm.Scrypt => new(ScryptMemorySize, ScryptIterations),
            _ => throw new ArgumentOutOfRangeException(
                nameof(algorithm),
                algorithm,
                "Unknown key derivation algorithm."
            ),
        };
    }

    /// <summary>
    /// Determines whether this version derives keys with the given parameters: they lie within the
    /// floor and the ceiling of the function.
    /// </summary>
    /// <remarks>
    /// A Scrypt memory cost must also be a power of two, because it is the cost parameter N.
    /// </remarks>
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
            },
            KeyDerivationAlgorithm.Scrypt => parameters is
            {
                MemorySize: >= ScryptMinimumMemorySize and <= ScryptMaximumMemorySize,
                Iterations: >= ScryptMinimumIterations and <= ScryptMaximumIterations,
            }
                && int.IsPow2(parameters.MemorySize),
            _ => false,
        };
    }
}
