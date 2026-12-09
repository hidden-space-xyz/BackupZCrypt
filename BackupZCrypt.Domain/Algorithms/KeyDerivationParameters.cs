namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// The cost parameters of a memory-hard password-based key derivation function. An archive records
/// the parameters its master key was derived with, so a later build can make new archives costlier
/// to attack and still open the ones already written.
/// </summary>
/// <param name="MemorySize">The memory each derivation fills, in kibibytes.</param>
/// <param name="Iterations">
/// The time cost: the number of passes Argon2id makes over that memory, or the Scrypt
/// parallelization parameter p, the number of times Scrypt fills that memory and reads it back.
/// </param>
public readonly record struct KeyDerivationParameters(int MemorySize, int Iterations);
