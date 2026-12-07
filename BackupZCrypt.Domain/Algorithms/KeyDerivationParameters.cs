namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// The cost parameters of a memory-hard password-based key derivation function. An archive records
/// the parameters its master key was derived with, so a later build can make new archives costlier
/// to attack and still open the ones already written.
/// </summary>
/// <param name="MemorySize">The memory each derivation fills, in kibibytes.</param>
/// <param name="Iterations">The number of passes the derivation makes over that memory.</param>
/// <param name="Parallelism">The number of lanes the memory is split into.</param>
public readonly record struct KeyDerivationParameters(int MemorySize, int Iterations, int Parallelism);
