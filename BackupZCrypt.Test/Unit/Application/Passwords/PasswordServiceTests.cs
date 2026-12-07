using BackupZCrypt.Application.Passwords;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Passwords;

/// <summary>
/// Unit tests for the password service's strength rating, breach check and password generation.
/// </summary>
/// <remarks>
/// The strength estimator, the breach checker and the generator are substituted; what Passium makes of
/// real passwords is covered by the adapters' own tests and by the integration tests.
/// </remarks>
public sealed class PasswordServiceTests
{
    /// <summary>
    /// Every character class combined.
    /// </summary>
    private const PasswordGenerationOptions AllClasses =
        PasswordGenerationOptions.IncludeUppercase
        | PasswordGenerationOptions.IncludeLowercase
        | PasswordGenerationOptions.IncludeNumbers
        | PasswordGenerationOptions.IncludeSpecialCharacters;

    /// <summary>
    /// The substituted strength estimator the service rates passwords with.
    /// </summary>
    private readonly IPasswordStrengthEstimator estimator = Substitute.For<IPasswordStrengthEstimator>();

    /// <summary>
    /// The substituted breach checker the service checks passwords with.
    /// </summary>
    private readonly IPasswordBreachChecker breachChecker = Substitute.For<IPasswordBreachChecker>();

    /// <summary>
    /// The substituted generator the service generates passwords with.
    /// </summary>
    private readonly IPasswordGenerator generator = Substitute.For<IPasswordGenerator>();

    /// <summary>
    /// The password service under test, built over <see cref="estimator"/>, <see cref="breachChecker"/>
    /// and <see cref="generator"/>.
    /// </summary>
    private readonly PasswordService sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordServiceTests"/> class.
    /// </summary>
    public PasswordServiceTests()
    {
        this.sut = new PasswordService(this.estimator, this.breachChecker, this.generator);
    }

    [Theory]
    [InlineData(PasswordStrength.VeryWeak)]
    [InlineData(PasswordStrength.Weak)]
    [InlineData(PasswordStrength.Fair)]
    [InlineData(PasswordStrength.Good)]
    [InlineData(PasswordStrength.Strong)]
    internal void AnalyzePasswordStrength_ReturnsTheEstimatorsRatingForTheExactPassword(PasswordStrength strength)
    {
        _ = this.estimator.Estimate(" Kq7 mvB\t").Returns(strength);

        Assert.Equal(strength, this.sut.AnalyzePasswordStrength(" Kq7 mvB\t"));
    }

    [Theory]
    [InlineData(PasswordBreachStatus.Unavailable)]
    [InlineData(PasswordBreachStatus.NotBreached)]
    [InlineData(PasswordBreachStatus.Breached)]
    internal async Task CheckPasswordBreachAsync_ReturnsTheCheckersStatusForTheExactPasswordAndToken(
        PasswordBreachStatus status
    )
    {
        using CancellationTokenSource cancellation = new();
        _ = this.breachChecker.CheckAsync(" Kq7 mvB\t", cancellation.Token).Returns(status);

        Assert.Equal(status, await this.sut.CheckPasswordBreachAsync(" Kq7 mvB\t", cancellation.Token));
    }

    [Fact]
    internal async Task CheckPasswordBreachAsync_LongestAcceptedPassword_IsChecked()
    {
        var password = new string('a', PasswordConstants.MaxLength);
        _ = this.breachChecker.CheckAsync(password, Arg.Any<CancellationToken>())
            .Returns(PasswordBreachStatus.NotBreached);

        var status = await this.sut.CheckPasswordBreachAsync(password, TestContext.Current.CancellationToken);

        Assert.Equal(PasswordBreachStatus.NotBreached, status);
    }

    [Fact]
    internal async Task CheckPasswordBreachAsync_PasswordLongerThanTheMaximum_ThrowsWithoutChecking()
    {
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => this.sut.CheckPasswordBreachAsync(
                new string('a', PasswordConstants.MaxLength + 1),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Multiple(
            () => Assert.Equal("password", exception.ParamName),
            () => Assert.Empty(this.breachChecker.ReceivedCalls())
        );
    }

    [Fact]
    internal async Task CheckPasswordBreachAsync_NullPassword_ThrowsWithoutChecking()
    {
        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            () => this.sut.CheckPasswordBreachAsync(null!, TestContext.Current.CancellationToken)
        );

        Assert.Empty(this.breachChecker.ReceivedCalls());
    }

    [Theory]
    [InlineData(PasswordConstants.MinLength, PasswordGenerationOptions.IncludeNumbers)]
    [InlineData(50, AllClasses)]
    [InlineData(PasswordConstants.MaxLength, PasswordGenerationOptions.IncludeLowercase)]
    internal void GeneratePassword_AcceptedRequest_ReturnsTheGeneratorsPassword(
        int length,
        PasswordGenerationOptions options
    )
    {
        _ = this.generator.Generate(length, options).Returns("generated");

        Assert.Equal("generated", this.sut.GeneratePassword(length, options));
    }

    [Fact]
    internal void GeneratePassword_UndefinedFlagBesideAClass_IsNotPassedToTheGenerator()
    {
        _ = this.generator.Generate(16, PasswordGenerationOptions.IncludeUppercase).Returns("generated");

        var password = this.sut.GeneratePassword(
            16,
            PasswordGenerationOptions.IncludeUppercase | (PasswordGenerationOptions)(1 << 4)
        );

        Assert.Equal("generated", password);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(PasswordConstants.MinLength - 1)]
    [InlineData(PasswordConstants.MaxLength + 1)]
    internal void GeneratePassword_LengthOutsideTheAcceptedPasswordLengths_ThrowsWithoutGenerating(int length)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => this.sut.GeneratePassword(length, AllClasses)
        );

        Assert.Multiple(
            () => Assert.Equal("length", exception.ParamName),
            () => Assert.Empty(this.generator.ReceivedCalls())
        );
    }

    [Theory]
    [InlineData(PasswordGenerationOptions.None)]
    [InlineData((PasswordGenerationOptions)(1 << 4))]
    internal void GeneratePassword_NoCharacterClass_ThrowsWithoutGenerating(PasswordGenerationOptions options)
    {
        var exception = Assert.Throws<ArgumentException>(() => this.sut.GeneratePassword(16, options));

        Assert.Multiple(
            () => Assert.Equal("options", exception.ParamName),
            () => Assert.Empty(this.generator.ReceivedCalls())
        );
    }
}
