using ArchUnitNET.Fluent.Conditions;
using ArchUnitNET.Fluent.Syntax.Elements.Types.Classes;
using ArchUnitNET.xUnitV3;

using BackupZCrypt.ArchitectureTests.Support;

using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Holds the names the code relies on: interface prefixes, services behind their namesake interfaces, and the
/// view-model names the view locator resolves views by.
/// </summary>
public sealed class NamingConventionTests
{
    /// <summary>
    /// The namespace of the view models.
    /// </summary>
    private const string ViewModels = DesktopProject + ".ViewModels";

    /// <summary>
    /// The full name of the base class of every view model.
    /// </summary>
    private const string ViewModelBase = ViewModels + ".ViewModelBase";

    [Fact]
    internal void InterfacesArePrefixedWithI()
    {
        Interfaces()
            .That()
            .ResideInNamespaceMatching(TypeSets.InOrBelow(ShippingNamespace))
            .As("shipping interfaces")
            .Should()
            .HaveNameMatching("^I[A-Z]")
            .Because("interfaces are prefixed with I")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void ServicesAndValidatorsImplementTheirNamesakeInterface()
    {
        Classes()
            .That()
            .ResideInNamespaceMatching(TypeSets.InOrBelow(ShippingNamespace))
            .And()
            .HaveNameMatching("(Service|Validator)$")
            .As("services and validators")
            .Should()
            .FollowCustomCondition(
                type => new ConditionResult(
                    type,
                    type.ImplementedInterfaces.Any(contract => contract.Name == "I" + type.Name),
                    $"does not implement I{type.Name}"
                ),
                "implement the interface named after them"
            )
            .Because("consumers receive a service or a validator through its abstraction, so it can be replaced in tests")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void ClassesNamedViewModelDeriveFromViewModelBase()
    {
        Classes()
            .That()
            .HaveNameMatching("ViewModel(Base)?$")
            .And()
            .DoNotHaveFullName(ViewModelBase)
            .As("classes named *ViewModel")
            .Should()
            .BeAssignableTo(ViewModelBaseClass())
            .Because("the view locator and the shell only recognize view models that derive from ViewModelBase")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void ViewModelsAreNamedViewModelAndLiveInViewModels()
    {
        Classes()
            .That()
            .AreAssignableTo(ViewModelBaseClass())
            .And()
            .AreNotAbstract()
            .As("view models")
            .Should()
            .HaveNameEndingWith("ViewModel")
            .AndShould()
            .ResideInNamespace(ViewModels)
            .Because("the view locator maps ViewModels.FooViewModel to Views.FooView by name")
            .Check(ProjectArchitecture.Value);
    }

    [Fact]
    internal void EveryPageViewModelHasTheViewTheLocatorResolves()
    {
        var typeNames = ProjectArchitecture.Value.Types.Select(static type => type.FullName).ToHashSet(StringComparer.Ordinal);

        Classes()
            .That()
            .AreAssignableTo(ViewModelBaseClass())
            .And()
            .AreNotAbstract()
            .And()
            .DoNotHaveFullName(ViewModels + ".MainWindowViewModel")
            .As("page view models")
            .Should()
            .FollowCustomCondition(
                type =>
                {
                    var view = type.FullName
                        .Replace(".ViewModels.", ".Views.", StringComparison.Ordinal)
                        .Replace("ViewModel", "View", StringComparison.Ordinal);
                    return new ConditionResult(type, typeNames.Contains(view), "has no view " + view);
                },
                "have the view the view locator resolves"
            )
            .Because("the view locator finds a page's view by name at run time, and shows a placeholder when it is missing; the shell's view model is the main window's data context instead")
            .Check(ProjectArchitecture.Value);
    }

    /// <summary>
    /// Selects the base class of every view model.
    /// </summary>
    /// <returns>The selection.</returns>
    private static GivenClassesConjunctionWithDescription ViewModelBaseClass()
    {
        return Classes().That().HaveFullName(ViewModelBase).As("ViewModelBase");
    }
}
