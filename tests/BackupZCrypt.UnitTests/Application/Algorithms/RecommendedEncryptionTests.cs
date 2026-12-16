using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;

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
}
