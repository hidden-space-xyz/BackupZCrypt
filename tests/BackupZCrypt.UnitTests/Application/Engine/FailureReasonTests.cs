using System.Security.Cryptography;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="FailureReason"/>.
/// </summary>
public sealed class FailureReasonTests
{
    /// <summary>
    /// Gets the failures that have a reason of their own, with that reason.
    /// </summary>
    public static TheoryData<Exception, MessageCode> KnownFailures => new()
    {
        { new MissingChunkException(), MessageCode.ReasonChunkMissing },
        { new MissingChunkException("pack gone"), MessageCode.ReasonChunkMissing },
        { new MissingChunkException("gone", new FileNotFoundException()), MessageCode.ReasonChunkMissing },
        { new UnauthorizedAccessException(), MessageCode.ReasonAccessDenied },
        { new FileNotFoundException(), MessageCode.ReasonFileNotFound },
        { new DirectoryNotFoundException(), MessageCode.ReasonFileNotFound },
        { new PathTooLongException(), MessageCode.ReasonPathTooLong },
        { new UnreachableNameException(), MessageCode.ReasonNameNotSupported },
        { new UnreachableNameException("dot"), MessageCode.ReasonNameNotSupported },
        { new UnreachableNameException("dot", new IOException()), MessageCode.ReasonNameNotSupported },
        { new CryptographicException(), MessageCode.ReasonDataCorrupted },
        { new InvalidDataException(), MessageCode.ReasonDataCorrupted },
        { new IOException("shared", unchecked((int)0x80070020)), MessageCode.ReasonFileInUse },
        { new IOException("locked", unchecked((int)0x80070021)), MessageCode.ReasonFileInUse },
        { new IOException("EAGAIN", 11), MessageCode.ReasonFileInUse },
        { new IOException("full", unchecked((int)0x80070070)), MessageCode.ReasonDiskFull },
        { new IOException("full", unchecked((int)0x80070027)), MessageCode.ReasonDiskFull },
        { new IOException("ENOSPC", 28), MessageCode.ReasonDiskFull },
    };

    [Theory]
    [MemberData(nameof(KnownFailures))]
    internal void AKnownFailureHasItsOwnReason(Exception exception, MessageCode expected)
    {
        MessageAssert.Equal(MessageAssert.Message(expected), FailureReason.From(exception));
    }

    [Fact]
    internal void AnyOtherFailureCarriesTheSystemMessage()
    {
        MessageAssert.Equal(
            MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "device not ready"),
            FailureReason.From(new IOException("device not ready", unchecked((int)0x80070015)))
        );
        MessageAssert.Equal(
            MessageAssert.Message(MessageCode.ReasonIoErrorFormat, "odd"),
            FailureReason.From(new InvalidOperationException("odd"))
        );
    }

    [Fact]
    internal void AMissingExceptionIsRejected()
    {
        _ = Assert.Throws<ArgumentNullException>(() => FailureReason.From(null!));
    }
}
