using System.Text;

using BackupZCrypt.Infrastructure.Passwords;

namespace BackupZCrypt.UnitTests.Infrastructure.Passwords;

/// <summary>
/// Tests how a password that is not well-formed UTF-16 is made well-formed exactly as the key
/// derivation reads it, so the password that is rated and checked is the one that protects the archive.
/// </summary>
public sealed class WellFormedPasswordTests
{
    [Theory]
    [InlineData(new int[] { }, new int[] { })]
    [InlineData(new[] { 0x61, 0x62 }, new[] { 0x61, 0x62 })]
    [InlineData(new[] { 0x61, 0xD800 }, new[] { 0x61, 0xFFFD })]
    [InlineData(new[] { 0xDC00, 0x61 }, new[] { 0xFFFD, 0x61 })]
    [InlineData(new[] { 0xDC00, 0xD800 }, new[] { 0xFFFD, 0xFFFD })]
    [InlineData(new[] { 0xD83D, 0xDE00 }, new[] { 0xD83D, 0xDE00 })]
    [InlineData(new[] { 0xD800, 0xD83D, 0xDE00 }, new[] { 0xFFFD, 0xD83D, 0xDE00 })]
    [InlineData(new[] { 0xD83D, 0xDE00, 0xDC00 }, new[] { 0xD83D, 0xDE00, 0xFFFD })]
    [InlineData(new[] { 0xD83D, 0x61, 0xDE00 }, new[] { 0xFFFD, 0x61, 0xFFFD })]
    internal void ReplaceUnpairedSurrogates_KeepsPairsAndReplacesStraySurrogatesAsUtf8EncodingDoes(
        int[] input,
        int[] expected
    )
    {
        var password = input.Select(static c => (char)c).ToArray();
        var typed = new string(password);

        WellFormedPassword.ReplaceUnpairedSurrogates(password);

        Assert.Equal(expected.Select(static c => (char)c), password);
        Assert.Equal(Encoding.UTF8.GetBytes(typed), Encoding.UTF8.GetBytes(password));
    }

    [Theory]
    [InlineData(new int[] { }, false)]
    [InlineData(new[] { 0x61, 0xFFFD, 0x7A }, false)]
    [InlineData(new[] { 0xD7FF, 0xE000 }, false)]
    [InlineData(new[] { 0xD83D, 0xDE00 }, true)]
    [InlineData(new[] { 0x61, 0xD800 }, true)]
    [InlineData(new[] { 0xDFFF }, true)]
    internal void HasSurrogates_DetectsAnySurrogatePairedOrNot(int[] password, bool expected)
    {
        Assert.Equal(expected, WellFormedPassword.HasSurrogates(password.Select(static c => (char)c).ToArray()));
    }
}
