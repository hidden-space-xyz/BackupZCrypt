using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// End-to-end tests of the password breach check as the application wires it: the password service
/// checking passwords with the real Passium checker, and a create refusing a breached password or asking
/// before it proceeds without the check.
/// </summary>
/// <remarks>
/// Tests must not depend on the network, so every check the real checker runs is cancelled before it
/// starts, and the create tests replace the checker with a substitute. Passium validates the password
/// before it looks at the token, so a cancellation shows the password reached it well-formed.
/// </remarks>
public sealed class PasswordBreachCheckTests
{
    /// <summary>
    /// The password every create in these tests chooses.
    /// </summary>
    private const string Password = "Correct-Horse-Battery-Staple-42";

    /// <summary>
    /// The substituted breach checker the create tests run against.
    /// </summary>
    private readonly IPasswordBreachChecker checker = Substitute.For<IPasswordBreachChecker>();

    [Fact]
    internal async Task Create_PasswordFoundInABreach_IsRefusedAndWritesNothing()
    {
        _ = this.checker.CheckAsync(Password, Arg.Any<CancellationToken>()).Returns(PasswordBreachStatus.Breached);
        await using var provider = TestHost.CreateProvider(this.UseChecker);
        using TempDir source = new();
        using TempDir destination = new();
        _ = source.WriteText("a.txt", "content");

        var result = await provider.GetRequiredService<IBackupOperations>()
            .CreateAsync(BreachCheckedCreate(source.Path, destination.Path), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.False(result.IsSuccess),
            () => Assert.Equal(MessageCode.PasswordBreached, Assert.Single(result.Errors).Code),
            () => Assert.Empty(Directory.EnumerateFileSystemEntries(destination.Path))
        );
    }

    [Fact]
    internal async Task Create_BreachServiceNotAnswering_AsksFirstAndCreatesTheBackupOnceTheUserContinues()
    {
        _ = this.checker.CheckAsync(Password, Arg.Any<CancellationToken>()).Returns(PasswordBreachStatus.Unavailable);
        await using var provider = TestHost.CreateProvider(this.UseChecker);
        var operations = provider.GetRequiredService<IBackupOperations>();
        using TempDir source = new();
        using TempDir destination = new();
        _ = source.WriteText("a.txt", "content");
        var request = BreachCheckedCreate(source.Path, destination.Path);

        var asked = await operations.CreateAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var writtenWhileAsking = Directory.EnumerateFileSystemEntries(destination.Path).Any();
        var confirmed = await operations.CreateAsync(
            request with { ProceedOnWarnings = true },
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(asked.Value.NeedsWarningConfirmation),
            () => Assert.Equal(MessageCode.PasswordBreachCheckUnavailable, Assert.Single(asked.Value.PendingWarnings).Code),
            () => Assert.False(writtenWhileAsking),
            () => Assert.True(confirmed.Value.Completion!.IsSuccess)
        );
    }

    [Fact]
    internal async Task Create_BreachCheckTurnedOff_NeverConsultsTheService()
    {
        await using var provider = TestHost.CreateProvider(this.UseChecker);
        using TempDir source = new();
        using TempDir destination = new();
        _ = source.WriteText("a.txt", "content");

        var result = await provider.GetRequiredService<IBackupOperations>()
            .CreateAsync(
                BreachCheckedCreate(source.Path, destination.Path) with { CheckPasswordBreach = false },
                cancellationToken: TestContext.Current.CancellationToken
            );

        Assert.True(result.Value.Completion!.IsSuccess);
        _ = await this.checker.DidNotReceive().CheckAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task CheckPasswordBreachAsync_PasswordSplitAtTheMaximumLength_ReachesPassiumWellFormed()
    {
        await using var provider = TestHost.CreateProvider();
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        var password = new string('a', PasswordConstants.MaxLength - 1) + '\uD83D';

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetRequiredService<IPasswordService>().CheckPasswordBreachAsync(password, cancellation.Token)
        );
    }

    [Fact]
    internal async Task CheckPasswordBreachAsync_PasswordLongerThanTheMaximum_IsRefused()
    {
        await using var provider = TestHost.CreateProvider();

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => provider.GetRequiredService<IPasswordService>().CheckPasswordBreachAsync(
                new string('a', PasswordConstants.MaxLength + 1),
                TestContext.Current.CancellationToken
            )
        );
    }

    /// <summary>
    /// Builds a create with a strong password that asks for the breach check.
    /// </summary>
    /// <param name="source">The folder to back up.</param>
    /// <param name="destination">The folder the backup is written into.</param>
    /// <returns>The create request.</returns>
    private static CreateBackupRequest BreachCheckedCreate(string source, string destination)
    {
        return new CreateBackupRequest(
            source,
            destination,
            Password,
            Password,
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            CheckPasswordBreach: true
        );
    }

    /// <summary>
    /// Replaces the real breach checker with the substitute, so no create in these tests reaches the network.
    /// </summary>
    /// <param name="services">The production registrations.</param>
    private void UseChecker(IServiceCollection services)
    {
        _ = services.AddSingleton(this.checker);
    }
}
