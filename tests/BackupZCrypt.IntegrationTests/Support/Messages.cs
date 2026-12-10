using System.Globalization;

using BackupZCrypt.Application.Common;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Renders localizable messages as compact, culture-independent text, such as
/// <c>FileBackupErrorFormat(docs/a.txt, ReasonFileInUse)</c>, so a test can assert the exact code and
/// arguments of every message in one readable comparison.
/// </summary>
internal static class Messages
{
    internal static string Describe(LocalizableMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return message.Args.Count is 0
            ? message.Code.ToString()
            : message.Code + "(" + string.Join(", ", message.Args.Select(DescribeArgument)) + ")";
    }

    internal static string[] Describe(IEnumerable<LocalizableMessage> messages)
    {
        return [.. messages.Select(Describe)];
    }

    internal static string Format(MessageCode code, params object[] args)
    {
        return Describe(new LocalizableMessage(code, args));
    }

    private static string DescribeArgument(object argument)
    {
        return argument switch
        {
            LocalizableMessage nested => Describe(nested),
            PathSample sample => "[" + string.Join("|", sample.Paths) + (sample.IsTruncated ? "|..." : string.Empty) + "]",
            ByteCount count => count.Bytes.ToString(CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => argument.ToString() ?? string.Empty,
        };
    }
}
