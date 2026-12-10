using BackupZCrypt.Application.Common;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Common;

/// <summary>
/// Tests for <see cref="Result"/> and <see cref="Result{T}"/>.
/// </summary>
public sealed class ResultTests
{
    [Fact]
    internal void SuccessCarriesNoErrors()
    {
        var result = Result.Success();

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Errors);
    }

    [Fact]
    internal void FailureFromACodeCarriesThatCodeAndItsArguments()
    {
        var result = Result.Failure(MessageCode.UnexpectedErrorFormat, "disk", 3);

        Assert.False(result.IsSuccess);
        MessageAssert.Equal([MessageAssert.Message(MessageCode.UnexpectedErrorFormat, "disk", 3)], result.Errors);
    }

    [Fact]
    internal void FailureFromMessagesKeepsTheirOrder()
    {
        var result = Result.Failure(
            MessageAssert.Message(MessageCode.PasswordRequired),
            MessageAssert.Message(MessageCode.SourcePathEmpty)
        );

        Assert.False(result.IsSuccess);
        MessageAssert.Codes([MessageCode.PasswordRequired, MessageCode.SourcePathEmpty], result.Errors);
    }

    [Fact]
    internal void AMessageCodeConvertsToAFailure()
    {
        Result result = MessageCode.BackupInUse;
        Result<int> typed = MessageCode.BackupInUse;

        Assert.False(result.IsSuccess);
        Assert.False(typed.IsSuccess);
        MessageAssert.Equal([MessageAssert.Message(MessageCode.BackupInUse)], result.Errors);
        MessageAssert.Equal([MessageAssert.Message(MessageCode.BackupInUse)], typed.Errors);
    }

    [Fact]
    internal void ATypedSuccessExposesItsValue()
    {
        Result<string> converted = "value";
        var created = Result<string>.Success("other");

        Assert.True(converted.IsSuccess);
        Assert.Equal("value", converted.Value);
        Assert.Empty(converted.Errors);
        Assert.Equal("other", created.Value);
    }

    [Fact]
    internal void ATypedSuccessMayCarryNull()
    {
        var result = Result<string?>.Success(null);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    internal void ReadingTheValueOfATypedFailureThrows()
    {
        var fromCode = Result<int>.Failure(MessageCode.InvalidPassword);
        var fromMessages = Result<int>.Failure(MessageAssert.Message(MessageCode.ManifestDamaged));

        _ = Assert.Throws<InvalidOperationException>(() => fromCode.Value);
        _ = Assert.Throws<InvalidOperationException>(() => fromMessages.Value);
        MessageAssert.Codes([MessageCode.InvalidPassword], fromCode.Errors);
        MessageAssert.Codes([MessageCode.ManifestDamaged], fromMessages.Errors);
    }
}
