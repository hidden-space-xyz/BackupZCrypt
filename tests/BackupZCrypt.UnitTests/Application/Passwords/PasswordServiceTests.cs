using BackupZCrypt.Application.Passwords;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Passwords;

/// <summary>
/// Tests for <see cref="PasswordService"/>.
/// </summary>
public sealed class PasswordServiceTests
{
    private const PasswordGenerationOptions AllClasses =
        PasswordGenerationOptions.IncludeUppercase
        | PasswordGenerationOptions.IncludeLowercase
        | PasswordGenerationOptions.IncludeNumbers
        | PasswordGenerationOptions.IncludeSpecialCharacters;

    private readonly IPasswordStrengthEstimator estimator = Substitute.For<IPasswordStrengthEstimator>();

    private readonly IPasswordBreachChecker breachChecker = Substitute.For<IPasswordBreachChecker>();

    private readonly IPasswordGenerator generator = Substitute.For<IPasswordGenerator>();

    private readonly PasswordService service;

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordServiceTests"/> class.
    /// </summary>
    public PasswordServiceTests()
    {
        this.service = new PasswordService(this.estimator, this.breachChecker, this.generator);
    }

    [Fact]
    internal void StrengthComesFromTheEstimator()
    {
        _ = this.estimator.Estimate("hunter2").Returns(PasswordStrength.Weak);

        Assert.Equal(PasswordStrength.Weak, this.service.AnalyzePasswordStrength("hunter2"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(PasswordConstants.MaxLength)]
    internal async Task APasswordWithinTheLengthLimitIsCheckedAgainstBreaches(int length)
    {
        var password = new string('x', length);
        _ = this.breachChecker.CheckAsync(password, TestContext.Current.CancellationToken).Returns(PasswordBreachStatus.Breached);

        var status = await this.service.CheckPasswordBreachAsync(password, TestContext.Current.CancellationToken);

        Assert.Equal(PasswordBreachStatus.Breached, status);
    }

    [Fact]
    internal async Task APasswordTooLongToBeAnArchivePasswordIsNeverSentForChecking()
    {
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => this.service.CheckPasswordBreachAsync(new string('x', PasswordConstants.MaxLength + 1), TestContext.Current.CancellationToken)
        );

        Assert.Equal("password", exception.ParamName);
        Assert.Empty(this.breachChecker.ReceivedCalls());
    }

    [Fact]
    internal async Task AMissingPasswordIsRejected()
    {
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => this.service.CheckPasswordBreachAsync(null!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(PasswordConstants.MinLength)]
    [InlineData(PasswordConstants.MaxLength)]
    internal void GenerationAcceptsLengthsWithinTheLimits(int length)
    {
        _ = this.generator.Generate(length, AllClasses).Returns("generated");

        Assert.Equal("generated", this.service.GeneratePassword(length, AllClasses));
    }

    [Theory]
    [InlineData(PasswordConstants.MinLength - 1)]
    [InlineData(PasswordConstants.MaxLength + 1)]
    internal void GenerationRejectsLengthsOutsideTheLimits(int length)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => this.service.GeneratePassword(length, AllClasses));
        Assert.Empty(this.generator.ReceivedCalls());
    }

    [Theory]
    [InlineData(PasswordGenerationOptions.None)]
    [InlineData((PasswordGenerationOptions)(1 << 6))]
    internal void GenerationNeedsACharacterClass(PasswordGenerationOptions options)
    {
        var exception = Assert.Throws<ArgumentException>(() => this.service.GeneratePassword(16, options));

        Assert.Equal("options", exception.ParamName);
    }

    [Fact]
    internal void UnknownOptionFlagsAreNotPassedToTheGenerator()
    {
        _ = this.generator.Generate(20, PasswordGenerationOptions.IncludeNumbers).Returns("12345678901234567890");

        var password = this.service.GeneratePassword(20, PasswordGenerationOptions.IncludeNumbers | (PasswordGenerationOptions)(1 << 7));

        Assert.Equal("12345678901234567890", password);
    }
}
