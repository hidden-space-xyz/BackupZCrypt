using System.Collections;
using System.Globalization;
using System.Resources;

using BackupZCrypt.Desktop.Resources;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Reads the entries embedded from <c>Strings.resx</c> and <c>Strings.es.resx</c>, one culture at a time and
/// without falling back to the parent culture, so a key missing from a translation is not hidden.
/// </summary>
internal static class DesktopResources
{
    private static readonly ResourceManager Manager = new(
        "BackupZCrypt.Desktop.Resources.Strings",
        typeof(Strings).Assembly
    );

    private static readonly Lazy<IReadOnlyDictionary<string, string>> NeutralEntries = new(() => Read(CultureInfo.InvariantCulture));

    private static readonly Lazy<IReadOnlyDictionary<string, string>> SpanishEntries = new(() => Read(CultureInfo.GetCultureInfo("es")));

    /// <summary>
    /// Gets the names of the cultures the application ships text for: the neutral (English) resources and
    /// the Spanish translation.
    /// </summary>
    public static TheoryData<string> CultureNames => ["", "es"];

    /// <summary>
    /// Gets the entries of the neutral (English) resources.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Neutral => NeutralEntries.Value;

    /// <summary>
    /// Gets the entries of the Spanish translation.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Spanish => SpanishEntries.Value;

    /// <summary>
    /// Gets the entries of the culture with the given name.
    /// </summary>
    /// <param name="cultureName">An empty name for the neutral resources, or <c>es</c>.</param>
    /// <returns>The entries, keyed by resource name.</returns>
    public static IReadOnlyDictionary<string, string> Of(string cultureName)
    {
        return cultureName switch
        {
            "" => Neutral,
            "es" => Spanish,
            _ => throw new ArgumentOutOfRangeException(nameof(cultureName), cultureName, "The application ships no such translation."),
        };
    }

    private static Dictionary<string, string> Read(CultureInfo culture)
    {
        var set = Manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources are embedded for the culture '{culture.Name}'.");

        var entries = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (DictionaryEntry entry in set)
        {
            entries.Add((string)entry.Key, entry.Value as string ?? throw new InvalidOperationException($"The resource '{entry.Key}' is not a string."));
        }

        return entries;
    }
}
