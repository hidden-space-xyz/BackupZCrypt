using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Pins the dependencies between the shipping projects to the inward-pointing graph AGENTS.md documents.
/// </summary>
public sealed class LayerDependencyTests
{
    /// <summary>
    /// Gets the shipping projects.
    /// </summary>
    public static TheoryData<string> Layers => [.. LayerDependencies.Keys];

    [Theory]
    [MemberData(nameof(Layers))]
    internal void LayerDependsOnlyOnTheLayersInsideIt(string layer)
    {
        var allowed = LayerDependencies[layer];
        var forbidden = LayerDependencies.Keys.Except([layer, .. allowed]);

        TypeSets
            .Code(layer + " types", layer)
            .Should()
            .NotDependOnAny(TypeSets.Code("types of " + string.Join(", ", forbidden), forbidden))
            .Because(
                $"{layer} may only use {(allowed.Length is 0 ? "no other project" : string.Join(", ", allowed))}: "
                    + "project dependencies point inward only"
            )
            .Check(ProjectArchitecture.Value);
    }
}
