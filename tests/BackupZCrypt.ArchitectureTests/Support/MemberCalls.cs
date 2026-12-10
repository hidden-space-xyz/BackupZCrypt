using ArchUnitNET.Domain;
using ArchUnitNET.Domain.Dependencies;
using ArchUnitNET.Fluent.Conditions;

namespace BackupZCrypt.ArchitectureTests.Support;

/// <summary>
/// Checks the methods a type calls, for the rules a type-level dependency cannot express, such as the few
/// members of an otherwise allowed type that reach the machine.
/// </summary>
internal static class MemberCalls
{
    /// <summary>
    /// Passes when a type calls none of the named methods of a type, whatever their overload.
    /// </summary>
    /// <param name="type">The calling type.</param>
    /// <param name="declaringType">The full name of the type that declares the methods.</param>
    /// <param name="methodNames">The method names, such as <c>Exists</c>.</param>
    /// <returns>The condition result, naming the offending calls when it fails.</returns>
    internal static ConditionResult CallsNone(IType type, string declaringType, params IReadOnlyCollection<string> methodNames)
    {
        var offending = type.Dependencies
            .OfType<MethodCallDependency>()
            .Select(static call => call.TargetMember)
            .Where(member =>
                member.DeclaringType.FullName == declaringType
                && methodNames.Any(name => member.Name.StartsWith(name + "(", StringComparison.Ordinal))
            )
            .Select(static member => member.FullName)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        return new ConditionResult(type, offending.Count is 0, "calls " + string.Join(" and ", offending));
    }
}
