using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// Finds controls by the automation identifiers the views give them, the same handles a UI automation client
/// would use. The search covers the logical tree as well as the visual one, so a control inside a hidden part of a
/// view, which has never been laid out and so has no visual parent yet, is found too.
/// </summary>
internal static class VisualTreeQueries
{
    public static T ByAutomationId<T>(this Visual root, string automationId)
        where T : Control
    {
        var visualMatches = root.GetVisualDescendants().OfType<T>();
        var logicalMatches = root is ILogical logical ? logical.GetLogicalDescendants().OfType<T>() : [];
        var matches = visualMatches
            .Concat(logicalMatches)
            .Distinct()
            .Where(control => string.Equals(AutomationProperties.GetAutomationId(control), automationId, StringComparison.Ordinal))
            .ToList();

        Assert.True(matches.Count == 1, $"Expected one {typeof(T).Name} with automation id '{automationId}', found {matches.Count}.");
        return matches[0];
    }

    public static List<T> Descendants<T>(this Visual root)
        where T : Visual
    {
        return [.. root.GetVisualDescendants().OfType<T>()];
    }

    public static bool IsEffectivelyShown(this Visual visual)
    {
        return visual.IsVisible && TopLevel.GetTopLevel(visual) is not null && visual.GetVisualAncestors().All(ancestor => ancestor.IsVisible);
    }
}
