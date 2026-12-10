using BackupZCrypt.Application.Backup;
using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Unit.Application.Backup;

/// <summary>
/// Unit tests for the per-operation backup requests. A record prints every member by default, so
/// each request must keep the password, and a create also its confirmation, out of
/// <see cref="object.ToString"/>, where a log line, exception message, or debugger watch would
/// otherwise capture it.
/// </summary>
public sealed class BackupRequestTests
{
    /// <summary>
    /// The secret every request is built with, which must never appear in its text.
    /// </summary>
    private const string Secret = "hunter2-secret";

    /// <summary>
    /// Supplies one request of every type, each built with <see cref="Secret"/> as its password.
    /// </summary>
    /// <returns>The requests to format.</returns>
    public static TheoryData<object> EveryRequest()
    {
        return
        [
            new CreateBackupRequest(
                "source",
                "archive",
                Secret,
                Secret,
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id
            ),
            new UpdateBackupRequest("source", "archive", Secret),
            new RestoreBackupRequest("archive", "restored", Secret),
            new VerifyBackupRequest("archive", Secret),
        ];
    }

    [Theory]
    [MemberData(nameof(EveryRequest), DisableDiscoveryEnumeration = true)]
    internal void ToString_OfEveryRequest_RedactsThePasswordButKeepsThePaths(object request)
    {
        var text = request.ToString()!;

        Assert.Multiple(
            () => Assert.DoesNotContain(Secret, text, StringComparison.Ordinal),
            () => Assert.Contains("Password = ***", text, StringComparison.Ordinal),
            () => Assert.Contains("archive", text, StringComparison.Ordinal)
        );
    }

    [Fact]
    internal void ToString_OfACreate_RedactsTheConfirmationAndKeepsTheAlgorithmsAndTheBreachCheck()
    {
        var request = new CreateBackupRequest(
            "source",
            "archive",
            Secret,
            "another-secret",
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.Full,
            CheckPasswordBreach: true
        );

        var text = request.ToString();

        Assert.Multiple(
            () => Assert.DoesNotContain("another-secret", text, StringComparison.Ordinal),
            () => Assert.Contains("ConfirmPassword = ***", text, StringComparison.Ordinal),
            () => Assert.Contains("EncryptionAlgorithm = XChaCha20Poly1305", text, StringComparison.Ordinal),
            () => Assert.Contains("KeyDerivationAlgorithm = Argon2id", text, StringComparison.Ordinal),
            () => Assert.Contains("Compression = Full", text, StringComparison.Ordinal),
            () => Assert.Contains("CheckPasswordBreach = True", text, StringComparison.Ordinal)
        );
    }
}
