using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Unit.Application.Algorithms;

/// <summary>
/// Unit tests for <see cref="RecommendedEncryption"/>: AEGIS-256 is only the default where the
/// processor computes AES rounds in hardware.
/// </summary>
public sealed class RecommendedEncryptionTests
{
    [Theory]
    [InlineData(true, EncryptionAlgorithm.Aegis256)]
    [InlineData(false, EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void For_PicksTheCipherForTheProcessor(bool hasAesInstructions, EncryptionAlgorithm expected)
    {
        Assert.Equal(expected, RecommendedEncryption.For(hasAesInstructions));
    }

    [Fact]
    internal void ForThisComputer_FollowsTheAesInstructionsOfTheProcessorRunningTheTests()
    {
        var hasAesInstructions = System.Runtime.Intrinsics.X86.Aes.IsSupported
            || System.Runtime.Intrinsics.Arm.Aes.IsSupported;

        Assert.Equal(RecommendedEncryption.For(hasAesInstructions), RecommendedEncryption.ForThisComputer);
    }
}
