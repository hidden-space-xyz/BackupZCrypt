using System.Globalization;

using BackupZCrypt.Application.Common;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// Compares localizable messages by their code and their arguments, nested messages and path samples
/// included, and reports a difference as readable text.
/// </summary>
internal static class MessageAssert
{
    public static void Equal(IEnumerable<LocalizableMessage> expected, IEnumerable<LocalizableMessage> actual)
    {
        Assert.Equal(expected.Select(Describe).ToList(), actual.Select(Describe).ToList());
    }

    public static void Equal(LocalizableMessage expected, LocalizableMessage actual)
    {
        Assert.Equal(Describe(expected), Describe(actual));
    }

    public static void Codes(IEnumerable<MessageCode> expected, IEnumerable<LocalizableMessage> actual)
    {
        Assert.Equal(expected.ToList(), actual.Select(static message => message.Code).ToList());
    }

    public static LocalizableMessage Message(MessageCode code, params object[] args)
    {
        return new LocalizableMessage(code, args);
    }

    public static string Describe(LocalizableMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return message.Code + "(" + string.Join(", ", message.Args.Select(DescribeArgument)) + ")";
    }

    private static string DescribeArgument(object argument)
    {
        return argument switch
        {
            LocalizableMessage nested => Describe(nested),
            PathSample sample => "PathSample[" + string.Join("|", sample.Paths) + (sample.IsTruncated ? "|..." : string.Empty) + "]",
            ByteCount bytes => "ByteCount(" + bytes.Bytes.ToString(CultureInfo.InvariantCulture) + ")",
            string text => "\"" + text + "\"",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => argument.ToString() ?? string.Empty,
        };
    }
}
