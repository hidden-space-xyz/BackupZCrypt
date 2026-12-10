using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;

using ArmAes = System.Runtime.Intrinsics.Arm.Aes;
using X86Aes = System.Runtime.Intrinsics.X86.Aes;

namespace BackupZCrypt.UnitTests.Application.Algorithms;

/// <summary>
/// Tests for <see cref="RecommendedEncryption"/>.
/// </summary>
public sealed class RecommendedEncryptionTests
{
    [Theory]
    [InlineData(true, EncryptionAlgorithm.Aegis256)]
    [InlineData(false, EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void RecommendsAegisOnlyWithAesInstructions(bool hasAesInstructions, EncryptionAlgorithm expected)
    {
        Assert.Equal(expected, RecommendedEncryption.For(hasAesInstructions));
    }

    [Fact]
    internal void ThisComputerGetsTheCipherItsProcessorSupports()
    {
        Assert.Equal(
            RecommendedEncryption.For(X86Aes.IsSupported || ArmAes.IsSupported),
            RecommendedEncryption.ForThisComputer
        );
    }
}
