using System.Text.RegularExpressions;

using ArchUnitNET.Fluent.Syntax.Elements.Types;

using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace BackupZCrypt.ArchitectureTests.Support;

/// <summary>
/// Builds the named type selections the rules are written in, so a violation reads in the terms of the
/// architecture rather than as a regular expression.
/// </summary>
internal static class TypeSets
{
    /// <summary>
    /// The namespace of the tracker a coverage run injects into every assembly it instruments on disk, which it
    /// does by default outside Windows.
    /// </summary>
    private const string CoverageInstrumentationNamespace = "Microsoft.CodeCoverage.Instrumentation";

    /// <summary>
    /// How long a match may run before it is given up.
    /// </summary>
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Decides whether a name matches a pattern, giving up rather than hanging on a pattern that backtracks
    /// without end.
    /// </summary>
    /// <param name="name">The namespace or type name.</param>
    /// <param name="pattern">The pattern, such as one <see cref="InOrBelow"/> builds.</param>
    /// <returns><see langword="true"/> when the name matches.</returns>
    internal static bool Matches(string name, string pattern)
    {
        return Regex.IsMatch(name, pattern, RegexOptions.None, MatchTimeout);
    }

    /// <summary>
    /// Builds a regular expression that matches each of the namespaces and every namespace below them.
    /// </summary>
    /// <param name="namespaces">The namespaces, such as <c>BackupZCrypt.Domain</c>.</param>
    /// <returns>The anchored pattern, which matches no namespace when <paramref name="namespaces"/> is empty.</returns>
    internal static string InOrBelow(params IEnumerable<string> namespaces)
    {
        var alternatives = string.Join('|', namespaces.Select(Regex.Escape));
        return alternatives.Length is 0 ? "^(?!)$" : $@"^({alternatives})(\..+)?$";
    }

    /// <summary>
    /// Selects the shipping types that reside in the namespaces or below them.
    /// </summary>
    /// <param name="description">How a violation names the selection.</param>
    /// <param name="namespaces">The namespaces.</param>
    /// <returns>The selection.</returns>
    internal static GivenTypesConjunctionWithDescription Code(string description, params IEnumerable<string> namespaces)
    {
        return Types().That().ResideInNamespaceMatching(InOrBelow(namespaces)).As(description);
    }

    /// <summary>
    /// Selects the shipping types that reside in one namespace or below it, but not in the excluded namespaces
    /// or below them.
    /// </summary>
    /// <param name="description">How a violation names the selection.</param>
    /// <param name="namespaceName">The namespace.</param>
    /// <param name="excluded">The namespaces left out.</param>
    /// <returns>The selection.</returns>
    internal static GivenTypesConjunctionWithDescription CodeExcept(
        string description,
        string namespaceName,
        params IEnumerable<string> excluded
    )
    {
        return Types()
            .That()
            .ResideInNamespaceMatching(InOrBelow(namespaceName))
            .And()
            .DoNotResideInNamespaceMatching(InOrBelow(excluded))
            .As(description);
    }

    /// <summary>
    /// Selects the types of a library, including the ones the shipping code only references.
    /// </summary>
    /// <param name="description">How a violation names the selection.</param>
    /// <param name="namespaces">The library's root namespaces.</param>
    /// <returns>The selection.</returns>
    internal static GivenTypesConjunctionWithDescription Library(string description, params IEnumerable<string> namespaces)
    {
        return Types(true).That().ResideInNamespaceMatching(InOrBelow(namespaces)).As(description);
    }

    /// <summary>
    /// Selects the types, including the ones the shipping code only references, that neither the base class
    /// library nor the shipping code defines, leaving out compiler-generated types and the tracker a coverage
    /// run injects into the assemblies it instruments on disk.
    /// </summary>
    /// <returns>The selection.</returns>
    internal static GivenTypesConjunctionWithDescription OutsideTheBaseClassLibrary()
    {
        return Types(true)
            .That()
            .DoNotResideInNamespaceMatching(
                InOrBelow("System", ArchitectureMap.ShippingNamespace, CoverageInstrumentationNamespace)
            )
            .And()
            .DoNotHaveNameStartingWith("<")
            .As("types outside the System namespaces");
    }

    /// <summary>
    /// Selects the types, including the ones the shipping code only references, whose full name matches a
    /// pattern.
    /// </summary>
    /// <param name="description">How a violation names the selection.</param>
    /// <param name="fullNamePattern">The anchored pattern the full names match.</param>
    /// <returns>The selection.</returns>
    internal static GivenTypesConjunctionWithDescription Named(string description, string fullNamePattern)
    {
        return Types(true).That().HaveFullNameMatching(fullNamePattern).As(description);
    }
}
