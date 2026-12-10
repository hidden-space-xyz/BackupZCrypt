using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Pins the layering of the Application features and the features and Domain areas the outer projects use.
/// </summary>
public sealed class FeatureDependencyTests
{
    /// <summary>
    /// Gets the Application features.
    /// </summary>
    public static TheoryData<string> Features => [.. FeatureDependencies.Keys];

    [Fact]
    internal void ApplicationTypesResideInTheDocumentedFeatures()
    {
        TypeSets
            .Code("Application types", ApplicationProject)
            .Should()
            .ResideInNamespaceMatching(TypeSets.InOrBelow(Below(ApplicationProject, FeatureDependencies.Keys)))
            .Because("every Application type belongs to a feature, and every feature has a place in the feature layering")
            .Check(ProjectArchitecture.Value);
    }

    [Theory]
    [MemberData(nameof(Features))]
    internal void FeatureDependsOnlyOnTheFeaturesBelowIt(string feature)
    {
        var allowed = FeatureDependencies[feature];

        TypeSets
            .Code(feature + " types", Below(ApplicationProject, [feature]))
            .Should()
            .NotDependOnAny(
                TypeSets.CodeExcept(
                    "Application types outside " + string.Join(", ", [feature, .. allowed]),
                    ApplicationProject,
                    Below(ApplicationProject, [feature, .. allowed])
                )
            )
            .Because(
                "Application features depend only downward, with Algorithms, Common, and FileSystem at the bottom "
                    + "and Engine below the use cases, so no feature reaches up or sideways"
            )
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void InfrastructureUsesOnlyTheFeaturesThatDeclareItsPorts()
    {
        TypeSets
            .Code("Infrastructure types", InfrastructureProject)
            .Should()
            .NotDependOnAny(
                TypeSets.CodeExcept(
                    "Application types outside " + string.Join(", ", InfrastructureApplicationFeatures),
                    ApplicationProject,
                    Below(ApplicationProject, InfrastructureApplicationFeatures)
                )
            )
            .Because("Infrastructure implements the Application ports and never drives the use cases, the engine, or the manifest service")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void DesktopUsesOnlyTheFeaturesAFrontEndDrives()
    {
        TypeSets
            .Code("Desktop types", DesktopProject)
            .Should()
            .NotDependOnAny(
                TypeSets.CodeExcept(
                    "Application types outside " + string.Join(", ", DesktopApplicationFeatures),
                    ApplicationProject,
                    Below(ApplicationProject, DesktopApplicationFeatures)
                )
            )
            .Because("the Desktop drives the back end through the use cases and never reaches the engine or the file-system ports")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void DesktopUsesOnlyTheAlgorithmIdentifiersOfTheDomain()
    {
        TypeSets
            .Code("Desktop types", DesktopProject)
            .Should()
            .NotDependOnAny(
                TypeSets.CodeExcept(
                    "Domain types outside " + string.Join(", ", DesktopDomainAreas),
                    DomainProject,
                    Below(DomainProject, DesktopDomainAreas)
                )
            )
            .Because("the archive format is the back end's business, and the Desktop only names the algorithms a user picks")
            .Check(ProjectArchitecture.Value);
    }
}
