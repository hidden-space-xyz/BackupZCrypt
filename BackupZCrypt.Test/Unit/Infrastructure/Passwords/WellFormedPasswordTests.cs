using BackupZCrypt.Infrastructure.Passwords;

namespace BackupZCrypt.Test.Unit.Infrastructure.Passwords;

/// <summary>
/// Unit tests for <see cref="WellFormedPassword"/>, which makes a password well-formed UTF-16 the way the
/// key derivation reads it.
/// </summary>
/// <remarks>
/// Unpaired surrogates are built in the test body, because theory data is serialized as UTF-8, which
/// cannot carry them.
/// </remarks>
public sealed class WellFormedPasswordTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("password", false)]
    [InlineData("contraseña", false)]
    [InlineData("�퟿", false)]
    [InlineData("\U0001F409", true)]
    internal void HasSurrogates_Password_ReportsAnySurrogate(string password, bool expected)
    {
        Assert.Equal(expected, WellFormedPassword.HasSurrogates(password));
    }

    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDBFF)]
    [InlineData(0xDC00)]
    [InlineData(0xDFFF)]
    internal void HasSurrogates_UnpairedSurrogate_IsReported(int surrogate)
    {
        Assert.True(WellFormedPassword.HasSurrogates("a" + (char)surrogate + "b"));
    }

    [Theory]
    [InlineData("password", 0xD83D, "")]
    [InlineData("", 0xDE00, "password")]
    [InlineData("x", 0xD83D, "password")]
    [InlineData("\U0001F409", 0xDE00, "\U0001F525")]
    internal void ReplaceUnpairedSurrogates_UnpairedSurrogate_BecomesTheReplacementCharacter(
        string before,
        int surrogate,
        string after
    )
    {
        var password = (before + (char)surrogate + after).ToCharArray();

        WellFormedPassword.ReplaceUnpairedSurrogates(password);

        Assert.Equal(before + WellFormedPassword.ReplacementCharacter + after, new string(password));
    }

    [Fact]
    internal void ReplaceUnpairedSurrogates_ReversedPair_ReplacesBothHalves()
    {
        var password = "\uDE00\uD83D".ToCharArray();

        WellFormedPassword.ReplaceUnpairedSurrogates(password);

        Assert.Equal("��", new string(password));
    }

    [Fact]
    internal void ReplaceUnpairedSurrogates_WellFormedPassword_IsLeftAsItIs()
    {
        const string Password = "Kq7#\U0001F409\U0001F525mvB\U0001F3B8";
        var password = Password.ToCharArray();

        WellFormedPassword.ReplaceUnpairedSurrogates(password);

        Assert.Equal(Password, new string(password));
    }
}
