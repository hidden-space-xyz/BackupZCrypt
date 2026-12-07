using BackupZCrypt.Application.Passwords;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Passwords;

/// <summary>
/// Unit tests for the password service's strength rating and password generation.
/// </summary>
/// <remarks>
/// The strength estimator and the generator are substituted; what Passium makes of real passwords is
/// covered by the adapters' own tests and by the integration tests.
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
    /// The substituted generator the service generates passwords with.
    /// </summary>
    private readonly IPasswordGenerator generator = Substitute.For<IPasswordGenerator>();

    /// <summary>
    /// The password service under test, built over <see cref="estimator"/> and <see cref="generator"/>.
    /// </summary>
    private readonly PasswordService sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordServiceTests"/> class.
    /// </summary>
    public PasswordServiceTests()
    {
        this.sut = new PasswordService(this.estimator, this.generator);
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
