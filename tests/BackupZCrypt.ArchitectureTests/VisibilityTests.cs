using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Hides the implementations front ends must not reach past the use cases and the composition root.
/// </summary>
public sealed class VisibilityTests
{
    [Fact]
    internal void InfrastructureExposesNoPublicTypes()
    {
        TypeSets
            .Code("Infrastructure types", InfrastructureProject)
            .Should()
            .NotBePublic()
            .Because("the port implementations are reached only through Composition's registrations, never named by a front end")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void TheBackupEngineIsInternalToApplication()
    {
        TypeSets
            .Code("Engine types", ApplicationProject + ".Engine")
            .Should()
            .NotBePublic()
            .Because("front ends drive the chunked backup engine only through the backup use cases")
            .Check(ProjectArchitecture.Value);
    }
}
