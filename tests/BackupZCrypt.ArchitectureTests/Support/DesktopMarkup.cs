using System.Xml.Linq;

using BackupZCrypt.TestUtilities.Repository;

namespace BackupZCrypt.ArchitectureTests.Support;

/// <summary>
/// One Avalonia markup file of the Desktop project and the CLR namespaces its XML namespace declarations map.
/// </summary>
/// <param name="RelativePath">The path relative to the Desktop project directory, with forward slashes.</param>
/// <param name="Folder">The top-level Desktop folder the file sits in, or the empty string for the project root.</param>
/// <param name="ClrNamespaces">The CLR namespaces the file's <c>using:</c> and <c>clr-namespace:</c> declarations map.</param>
internal sealed record class DesktopMarkup(string RelativePath, string Folder, IReadOnlyList<string> ClrNamespaces)
{
    /// <summary>
    /// The prefix of an Avalonia CLR namespace declaration.
    /// </summary>
    private const string UsingPrefix = "using:";

    /// <summary>
    /// The prefix of a XAML CLR namespace declaration, which may carry an <c>;assembly=</c> suffix.
    /// </summary>
    private const string ClrNamespacePrefix = "clr-namespace:";

    /// <summary>
    /// Reads every markup file of the Desktop project, leaving out build output.
    /// </summary>
    /// <returns>The markup files, ordered by path.</returns>
    internal static IReadOnlyList<DesktopMarkup> ReadAll()
    {
        var projectPath = RepositoryLayout.SourceProjectPath(ArchitectureMap.DesktopProject);
        return
        [
            .. Directory
                .EnumerateFiles(projectPath, "*.axaml", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(projectPath, path).Replace('\\', '/'))
                .Where(static path => !path.StartsWith("bin/", StringComparison.Ordinal) && !path.StartsWith("obj/", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .Select(path => Read(projectPath, path)),
        ];
    }

    /// <summary>
    /// Reads one markup file.
    /// </summary>
    /// <param name="projectPath">The Desktop project directory.</param>
    /// <param name="relativePath">The file's path relative to <paramref name="projectPath"/>, with forward slashes.</param>
    /// <returns>The file's CLR namespace declarations.</returns>
    private static DesktopMarkup Read(string projectPath, string relativePath)
    {
        var document = XDocument.Load(Path.Join(projectPath, relativePath));
        var separator = relativePath.IndexOf('/', StringComparison.Ordinal);
        var namespaces = document
            .Descendants()
            .SelectMany(static element => element.Attributes())
            .Where(static attribute => attribute.IsNamespaceDeclaration)
            .Select(static attribute => ClrNamespaceOf(attribute.Value))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        return new DesktopMarkup(relativePath, separator < 0 ? string.Empty : relativePath[..separator], [.. namespaces]);
    }

    /// <summary>
    /// Extracts the CLR namespace an XML namespace declaration maps.
    /// </summary>
    /// <param name="xmlNamespace">The declared XML namespace.</param>
    /// <returns>The CLR namespace, or <see langword="null"/> when the declaration maps a URI.</returns>
    private static string? ClrNamespaceOf(string xmlNamespace)
    {
        if (xmlNamespace.StartsWith(UsingPrefix, StringComparison.Ordinal))
        {
            return xmlNamespace[UsingPrefix.Length..];
        }

        if (xmlNamespace.StartsWith(ClrNamespacePrefix, StringComparison.Ordinal))
        {
            var clrNamespace = xmlNamespace[ClrNamespacePrefix.Length..];
            var assemblySeparator = clrNamespace.IndexOf(';', StringComparison.Ordinal);
            return assemblySeparator < 0 ? clrNamespace : clrNamespace[..assemblySeparator];
        }

        return null;
    }
}
