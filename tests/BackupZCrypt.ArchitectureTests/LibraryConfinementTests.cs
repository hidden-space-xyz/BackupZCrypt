using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Confines each third-party library, the container, and I/O to the code that wraps them.
/// </summary>
public sealed class LibraryConfinementTests
{
    /// <summary>
    /// Matches the types through which code touches the file system, the network, the console, processes, or
    /// the registry. Path helpers, streams, and I/O exceptions stay usable everywhere, because the ports
    /// traffic in them.
    /// </summary>
    private const string IoAccessTypePattern =
        @"^(System\.IO\.(File|FileInfo|FileStream|FileStreamOptions|FileSystemInfo|FileSystemWatcher|Directory"
        + @"|DirectoryInfo|DriveInfo|RandomAccess)|System\.IO\.(Enumeration|IsolatedStorage|MemoryMappedFiles|Pipes)\..+"
        + @"|System\.Net\..+|System\.Console|System\.Diagnostics\.Process(StartInfo)?|Microsoft\.Win32\..+)$";

    /// <summary>
    /// The members of <see cref="Path"/> that touch the file system rather than only compute a path.
    /// </summary>
    private static readonly string[] PathFileSystemMembers = ["Exists", "GetTempFileName"];

    [Fact]
    internal void ApplicationDependsOnlyOnTheBaseClassLibrary()
    {
        TypeSets
            .Code("Application types", ApplicationProject)
            .Should()
            .NotDependOnAny(
                Types(true)
                    .That()
                    .DoNotResideInNamespaceMatching(TypeSets.InOrBelow("System", ShippingNamespace))
                    .And()
                    .DoNotHaveNameStartingWith("<")
                    .As("types outside the System namespaces")
            )
            .Because("the use cases and the engine reach every library through a port Infrastructure implements")
            .Check(ProjectArchitecture.Value);
    }

    [Theory]
    [InlineData("NSec", InfrastructureProject + ".Algorithms.Encryption", InfrastructureProject + ".Algorithms.Hashing", InfrastructureProject + ".Algorithms.KeyDerivation")]
    [InlineData("ZstdSharp", InfrastructureProject + ".Algorithms.Compression")]
    [InlineData("Passium", InfrastructureProject + ".Passwords")]
    [InlineData("Avalonia", DesktopProject)]
    [InlineData("CommunityToolkit.Mvvm", DesktopProject)]
    internal void LibraryIsConfinedToTheCodeThatWrapsIt(string library, params string[] wrappers)
    {
        TypeSets
            .CodeExcept("shipping types outside " + string.Join(", ", wrappers), ShippingNamespace, wrappers)
            .Should()
            .NotDependOnAny(TypeSets.Library(library + " types", library))
            .Because($"{library} is an implementation detail of {string.Join(", ", wrappers)}, so replacing it touches nothing else")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void OnlyTheCompositionRootsUseTheContainer()
    {
        Types()
            .That()
            .ResideInNamespaceMatching(TypeSets.InOrBelow(ShippingNamespace))
            .And()
            .DoNotResideInNamespaceMatching(TypeSets.InOrBelow(CompositionProject))
            .And()
            .DoNotResideInNamespace(DesktopProject)
            .As("shipping types outside Composition and the Desktop root")
            .Should()
            .NotDependOnAny(TypeSets.Library("dependency-injection types", "Microsoft.Extensions.DependencyInjection"))
            .Because("services receive their dependencies through constructors; only the registrations and the application root touch the container")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void IoIsConfinedToInfrastructure()
    {
        TypeSets
            .CodeExcept("shipping types outside Infrastructure", ShippingNamespace, InfrastructureProject)
            .Should()
            .NotDependOnAny(TypeSets.Named("file-system, network, console, process, and registry types", IoAccessTypePattern))
            .AndShould()
            .FollowCustomCondition(
                static type => MemberCalls.CallsNone(type, "System.IO.Path", PathFileSystemMembers),
                "use Path only to compute paths"
            )
            .Because("the rest of the code reaches the machine through the file-system ports, which keeps it testable with in-memory fakes")
            .Check(ProjectArchitecture.Value);
    }
}
