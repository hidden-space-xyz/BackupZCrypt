using ArchUnitNET.Fluent.Syntax.Elements.Types.Interfaces;
using ArchUnitNET.xUnitV3;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.ArchitectureTests.Support;
using BackupZCrypt.Domain.Algorithms;

using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Keeps the algorithm strategies laid out by family: each implementation in its Infrastructure folder, named
/// after its family, and sealed and internal so it is reached only through its contract.
/// </summary>
public sealed class StrategyConventionTests
{
    [Theory]
    [InlineData(typeof(IEncryptionAlgorithmStrategy), "Encryption", "EncryptionStrategy")]
    [InlineData(typeof(IKeyDerivationAlgorithmStrategy), "KeyDerivation", "KeyDerivationStrategy")]
    [InlineData(typeof(IChunkHashStrategy), "Hashing", "ChunkHashStrategy")]
    [InlineData(typeof(ICompressionStrategy), "Compression", "CompressionStrategy")]
    [InlineData(typeof(IChunkingStrategy), "Chunking", "ChunkingStrategy")]
    internal void StrategyFamilyIsImplementedInItsAlgorithmFolder(Type family, string folder, string suffix)
    {
        Classes()
            .That()
            .AreAssignableTo(family)
            .And()
            .AreNotAbstract()
            .As(family.Name + " implementations")
            .Should()
            .ResideInNamespace($"{InfrastructureProject}.Algorithms.{folder}")
            .AndShould()
            .HaveNameEndingWith(suffix)
            .Because("each strategy family has one Infrastructure folder, and its implementations carry the family's name")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void StrategyImplementationsAreSealedAndInternal()
    {
        Classes()
            .That()
            .AreAssignableTo(StrategyContracts())
            .And()
            .AreNotAbstract()
            .As("strategy implementations")
            .Should()
            .BeSealed()
            .AndShould()
            .BeInternal()
            .Because("the back end selects a strategy through its contract and the strategy registry, never by its concrete type")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void ClassesNamedStrategyImplementAStrategyContract()
    {
        Classes()
            .That()
            .ResideInNamespaceMatching(TypeSets.InOrBelow(ShippingNamespace))
            .And()
            .HaveNameEndingWith("Strategy")
            .As("classes named *Strategy")
            .Should()
            .BeAssignableTo(StrategyContracts())
            .Because("the Strategy suffix promises an interchangeable implementation of a strategy family")
            .Check(ProjectArchitecture.Value);
    }

    /// <summary>
    /// Selects the strategy family contracts, the interfaces of Domain and Application named <c>I*Strategy</c>.
    /// </summary>
    /// <returns>The selection.</returns>
    private static GivenInterfacesConjunctionWithDescription StrategyContracts()
    {
        return Interfaces()
            .That()
            .ResideInNamespaceMatching(TypeSets.InOrBelow(DomainProject, ApplicationProject))
            .And()
            .HaveNameEndingWith("Strategy")
            .As("strategy contracts");
    }
}
