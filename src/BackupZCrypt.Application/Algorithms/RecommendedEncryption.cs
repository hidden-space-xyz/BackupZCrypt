using BackupZCrypt.Domain.Algorithms;

using ArmAes = System.Runtime.Intrinsics.Arm.Aes;
using X86Aes = System.Runtime.Intrinsics.X86.Aes;

namespace BackupZCrypt.Application.Algorithms;

/// <summary>
/// Picks the cipher new archives are encrypted with by default on the computer the application
/// runs on.
/// </summary>
/// <remarks>
/// AEGIS-256 is built on the AES round function: with the processor's AES instructions it is the
/// fastest cipher on offer, but without them libsodium computes it in software, slowly and with no
/// guarantee against timing side channels. XChaCha20-Poly1305 needs no help from the hardware, so it
/// is the default on a processor without AES instructions.
/// </remarks>
internal static class RecommendedEncryption
{
    /// <summary>
    /// Gets the cipher recommended for the processor the application runs on.
    /// </summary>
    internal static EncryptionAlgorithm ForThisComputer { get; } = For(X86Aes.IsSupported || ArmAes.IsSupported);

    /// <summary>
    /// Returns the cipher recommended for a processor.
    /// </summary>
    /// <param name="hasAesInstructions">Whether the processor has instructions that compute AES rounds.</param>
    /// <returns>AEGIS-256 with AES instructions, XChaCha20-Poly1305 without them.</returns>
    internal static EncryptionAlgorithm For(bool hasAesInstructions)
    {
        return hasAesInstructions ? EncryptionAlgorithm.Aegis256 : EncryptionAlgorithm.XChaCha20Poly1305;
    }
}
