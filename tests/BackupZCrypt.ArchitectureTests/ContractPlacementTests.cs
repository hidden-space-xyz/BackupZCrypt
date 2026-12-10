using System.Text.RegularExpressions;

using ArchUnitNET.Domain;
using ArchUnitNET.Fluent.Conditions;
using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Keeps every contract in the innermost layer whose code consumes it, and the ports of the Desktop with the
/// view models that own them.
/// </summary>
public sealed class ContractPlacementTests
{
    [Fact]
    internal void DomainContractsAreConsumedByDomainCode()
    {
        var domainPattern = TypeSets.InOrBelow(DomainProject);
        var consumers = ProjectArchitecture.Value.Types
            .Where(type => type is not Interface && Regex.IsMatch(type.Namespace.FullName, domainPattern))
            .ToList();

        Interfaces()
            .That()
            .ResideInNamespaceMatching(domainPattern)
            .As("Domain contracts")
            .Should()
            .FollowCustomCondition(
                contract => new ConditionResult(
                    contract,
                    consumers.Any(consumer => Consumes(consumer, contract)),
                    "is consumed by no Domain type, so it belongs in Application"
                ),
                "be consumed by Domain code"
            )
            .Because("a contract lives in the innermost layer whose code consumes it: the key schedule and the manifest codec consume the cipher, key-derivation, chunk hash, and compression contracts")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void InfrastructureDeclaresNoContracts()
    {
        TypeSets
            .Code("Infrastructure types", InfrastructureProject)
            .Should()
            .NotBe(Interfaces())
            .Because("Infrastructure implements the contracts of Domain and Application and declares none of its own")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void DesktopContractsAreThePortsTheViewModelsOwn()
    {
        Interfaces()
            .That()
            .ResideInNamespaceMatching(TypeSets.InOrBelow(DesktopProject))
            .As("Desktop contracts")
            .Should()
            .ResideInNamespace(DesktopProject + ".ViewModels")
            .Because("the view models consume the clipboard and folder-picker ports, so the ports live beside them")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void PlatformHoldsOnlyAdaptersOfTheViewModelPorts()
    {
        Classes()
            .That()
            .ResideInNamespace(DesktopProject + ".Platform")
            .As("Platform classes")
            .Should()
            .ImplementAnyInterfacesThat()
            .ResideInNamespace(DesktopProject + ".ViewModels")
            .Because("Platform holds the Avalonia adapters of the ports the view models own")
            .Check(ProjectArchitecture.Value);
    }

    /// <summary>
    /// Decides whether a type consumes a contract, using it rather than only implementing it.
    /// </summary>
    /// <param name="consumer">The type that may consume the contract.</param>
    /// <param name="contract">The contract.</param>
    /// <returns><see langword="true"/> when the type depends on the contract without implementing it.</returns>
    private static bool Consumes(IType consumer, Interface contract)
    {
        return consumer.Dependencies.Any(dependency => dependency.Target.FullName == contract.FullName)
            && consumer.ImplementedInterfaces.All(implemented => implemented.FullName != contract.FullName);
    }
}
