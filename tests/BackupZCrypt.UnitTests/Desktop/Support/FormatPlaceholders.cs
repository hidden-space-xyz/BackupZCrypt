using System.Globalization;
using System.Text.RegularExpressions;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Reads the composite-format placeholders, such as <c>{0}</c> or <c>{1:N0}</c>, out of a format string.
/// </summary>
internal static partial class FormatPlaceholders
{
    /// <summary>
    /// Gets the distinct argument indices the format string refers to.
    /// </summary>
    /// <param name="format">The format string.</param>
    /// <returns>The indices, in ascending order.</returns>
    public static IReadOnlyList<int> IndicesOf(string format)
    {
        return [.. Placeholder()
            .Matches(format)
            .Select(static match => int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture))
            .Distinct()
            .Order()];
    }

    [GeneratedRegex(@"\{(\d+)(?:,-?\d+)?(?::[^{}]*)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
