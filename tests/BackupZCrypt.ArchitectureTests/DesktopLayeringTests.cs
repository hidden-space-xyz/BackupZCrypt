using System.Text.RegularExpressions;

using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Pins the edges between the Desktop folders, read from both the compiled code and the markup.
/// </summary>
public sealed class DesktopLayeringTests
{
    /// <summary>
    /// Gets the Desktop folders that hold code.
    /// </summary>
    public static TheoryData<string> Folders => [.. DesktopFolderDependencies.Keys];

    [Fact]
    internal void DesktopTypesResideInTheRootOrADocumentedFolder()
    {
        TypeSets
            .Code("Desktop types", DesktopProject)
            .Should()
            .ResideInNamespaceMatching(
                $@"^{Regex.Escape(DesktopProject)}(\.({string.Join('|', DesktopFolderDependencies.Keys)})(\..+)?)?$"
            )
            .Because("every Desktop folder has a place in the Desktop layering")
            .Check(ProjectArchitecture.Value);
    }

    [Theory]
    [MemberData(nameof(Folders))]
    internal void FolderDependsOnlyOnTheFoldersItMayUse(string folder)
    {
        var allowed = DesktopFolderDependencies[folder];

        TypeSets
            .Code(folder + " types", Below(DesktopProject, [folder]))
            .Should()
            .NotDependOnAny(
                TypeSets.CodeExcept(
                    "Desktop types outside " + string.Join(", ", [folder, .. allowed]),
                    DesktopProject,
                    Below(DesktopProject, [folder, .. allowed])
                )
            )
            .Because(
                "the Desktop folders form a layering with the root as the composition root above them all, "
                    + "so no folder reaches up or sideways"
            )
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void PresentationLogicIsFreeOfAvalonia()
    {
        TypeSets
            .Code(string.Join(", ", AvaloniaFreeDesktopFolders) + " types", Below(DesktopProject, AvaloniaFreeDesktopFolders))
            .Should()
            .NotDependOnAny(TypeSets.Library("Avalonia types", "Avalonia"))
            .Because("view models and what they use run and are tested without a UI thread, reaching the platform only through the ports the ViewModels own")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void OnlyTheDesktopRootReferencesComposition()
    {
        Types()
            .That()
            .ResideInNamespaceMatching($@"^{Regex.Escape(DesktopProject)}\..+$")
            .As("Desktop types outside the root")
            .Should()
            .NotDependOnAny(TypeSets.Code("Composition types", CompositionProject))
            .Because("the application root builds the container; everything below it receives its dependencies")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void MarkupMapsOnlyTheNamespacesItsFolderMayUse()
    {
        var markup = DesktopMarkup.ReadAll();
        var violations = markup
            .SelectMany(file => file.ClrNamespaces
                .Where(clrNamespace => !MarkupMayUse(file.Folder, clrNamespace))
                .Select(clrNamespace => $"{file.RelativePath} maps {clrNamespace}"))
            .ToList();

        Assert.NotEmpty(markup);
        Assert.True(
            violations.Count is 0,
            "Markup maps namespaces its folder may not use, which the compiled-code rules cannot always see "
                + "because compiled bindings live in generated helpers:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, violations)
        );
    }

    /// <summary>
    /// Decides whether markup in a Desktop folder may map a CLR namespace, by the rules that hold its folder's code.
    /// </summary>
    /// <param name="folder">The top-level Desktop folder of the markup file, or the empty string for the root.</param>
    /// <param name="clrNamespace">The mapped CLR namespace.</param>
    /// <returns><see langword="true"/> when the namespace is one the folder's code may use.</returns>
    private static bool MarkupMayUse(string folder, string clrNamespace)
    {
        string[] allowed = folder.Length is 0
            ? [DesktopProject, CompositionProject, .. Below(ApplicationProject, DesktopApplicationFeatures), .. Below(DomainProject, DesktopDomainAreas)]
            :
            [
                .. Below(DesktopProject, [folder, .. DesktopFolderDependencies.GetValueOrDefault(folder, [])]),
                .. Below(ApplicationProject, DesktopApplicationFeatures),
                .. Below(DomainProject, DesktopDomainAreas),
            ];

        return !TypeSets.Matches(clrNamespace, TypeSets.InOrBelow(ShippingNamespace))
            || TypeSets.Matches(clrNamespace, TypeSets.InOrBelow(allowed));
    }
}
