using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Keeps the archive domain pure: no I/O and nothing beyond the base class library.
/// </summary>
public sealed class DomainPurityTests
{
    /// <summary>
    /// Matches the types through which code reaches the world outside the values it is handed: every
    /// <c>System.IO</c> type but the path helpers and the malformed-data exception, the network, the console,
    /// processes, the environment, and the registry.
    /// </summary>
    private const string IoTypePattern =
        @"^(System\.IO\.(?!(Path|InvalidDataException)$).+|System\.Net\..+|System\.Console|System\.Environment"
        + @"|System\.Diagnostics\.Process(StartInfo)?|Microsoft\.Win32\..+)$";

    /// <summary>
    /// The members of <see cref="Path"/> that read the file system or the process state rather than only
    /// compose a path string.
    /// </summary>
    private static readonly string[] PathIoMembers = ["Exists", "GetFullPath", "GetTempFileName", "GetTempPath"];

    [Fact]
    internal void DomainDoesNoIo()
    {
        TypeSets
            .Code("Domain types", DomainProject)
            .Should()
            .NotDependOnAny(TypeSets.Named("I/O, stream, console, process, and environment types", IoTypePattern))
            .AndShould()
            .FollowCustomCondition(
                static type => MemberCalls.CallsNone(type, "System.IO.Path", PathIoMembers),
                "use Path only to compose path strings"
            )
            .Because("the Domain does no I/O: it works on the bytes and values it is handed, so the archive format stays deterministic and testable in memory")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void DomainDependsOnlyOnTheBaseClassLibrary()
    {
        TypeSets
            .Code("Domain types", DomainProject)
            .Should()
            .NotDependOnAny(
                Types(true)
                    .That()
                    .DoNotResideInNamespaceMatching(TypeSets.InOrBelow("System", ShippingNamespace))
                    .And()
                    .DoNotHaveNameStartingWith("<")
                    .As("types outside the System namespaces")
            )
            .Because("the archive format must not hinge on a third-party library: the cryptography and compression libraries stay behind the Domain contracts")
            .Check(ProjectArchitecture.Value);
    }
}
