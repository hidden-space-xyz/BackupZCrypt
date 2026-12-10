using BackupZCrypt.Application.Backup;
using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Application.Backup;

/// <summary>
/// Tests for how <see cref="BackupRequest"/>, its derived requests, and <see cref="VerifyBackupRequest"/>
/// format themselves, which must never reveal a password.
/// </summary>
public sealed class BackupRequestTests
{
    private const string Secret = "Sup3r-Secret-Passw0rd";

    private const string Confirmation = "C0nfirm-Secret-Passw0rd";

    /// <summary>
    /// Gets a request of every kind with the text it formats to.
    /// </summary>
    public static TheoryData<BackupRequest, string> RequestsAndTheirText => new()
    {
        {
            new CreateBackupRequest(
                "/src",
                "/dst",
                Secret,
                Confirmation,
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Scrypt,
                CompressionMode.Full,
                ProceedOnWarnings: true,
                CheckPasswordBreach: true
            ),
            "CreateBackupRequest { SourcePath = /src, DestinationPath = /dst, Password = ***, ProceedOnWarnings = True, "
                + "ConfirmPassword = ***, EncryptionAlgorithm = Aegis256, KeyDerivationAlgorithm = Scrypt, "
                + "Compression = Full, CheckPasswordBreach = True }"
        },
        {
            new UpdateBackupRequest("/src", "/dst", Secret),
            "UpdateBackupRequest { SourcePath = /src, DestinationPath = /dst, Password = ***, ProceedOnWarnings = False }"
        },
        {
            new RestoreBackupRequest("/bkp", "/out", Secret, ProceedOnWarnings: true),
            "RestoreBackupRequest { SourcePath = /bkp, DestinationPath = /out, Password = ***, ProceedOnWarnings = True }"
        },
    };

    [Theory]
    [MemberData(nameof(RequestsAndTheirText))]
    internal void ARequestPrintsEveryMemberButItsPasswords(BackupRequest request, string expected)
    {
        var text = request.ToString();

        Assert.Equal(expected, text);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Confirmation, text, StringComparison.Ordinal);
    }

    [Fact]
    internal void ACopyMadeWithADifferentPasswordStillHidesIt()
    {
        var request = new RestoreBackupRequest("/bkp", "/out", "first") with { Password = Secret };

        Assert.DoesNotContain(Secret, request.ToString(), StringComparison.Ordinal);
        Assert.Equal(Secret, request.Password);
    }

    [Fact]
    internal void AVerifyRequestPrintsItsPathButNotItsPassword()
    {
        var request = new VerifyBackupRequest("/bkp", Secret);

        Assert.Equal("VerifyBackupRequest { BackupPath = /bkp, Password = *** }", request.ToString());
    }

    [Fact]
    internal void RedactionDoesNotChangeEquality()
    {
        var first = new UpdateBackupRequest("/src", "/dst", "one");
        var second = new UpdateBackupRequest("/src", "/dst", "two");

        Assert.Equal(first.ToString(), second.ToString());
        Assert.NotEqual(first, second);
    }
}
