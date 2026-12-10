namespace BackupZCrypt.ArchitectureTests.Support;

/// <summary>
/// The architecture AGENTS.md documents, as the tables the rules hold the compiled code and the markup to.
/// </summary>
internal static class ArchitectureMap
{
    /// <summary>
    /// The root namespace of all the shipping code.
    /// </summary>
    internal const string ShippingNamespace = "BackupZCrypt";

    /// <summary>
    /// The project and root namespace of the archive domain.
    /// </summary>
    internal const string DomainProject = "BackupZCrypt.Domain";

    /// <summary>
    /// The project and root namespace of the use cases, the backup engine, and the ports.
    /// </summary>
    internal const string ApplicationProject = "BackupZCrypt.Application";

    /// <summary>
    /// The project and root namespace of the port implementations.
    /// </summary>
    internal const string InfrastructureProject = "BackupZCrypt.Infrastructure";

    /// <summary>
    /// The project and root namespace of the dependency-injection registrations.
    /// </summary>
    internal const string CompositionProject = "BackupZCrypt.Composition";

    /// <summary>
    /// The project and root namespace of the Avalonia client.
    /// </summary>
    internal const string DesktopProject = "BackupZCrypt.Desktop";

    /// <summary>
    /// The Application features at the bottom of the feature layering, which depend on no other feature.
    /// </summary>
    private static readonly string[] BottomFeatures = ["Algorithms", "Common", "FileSystem"];

    /// <summary>
    /// Gets the projects each shipping project references.
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> ProjectReferences { get; } =
        new Dictionary<string, string[]>
        {
            [DomainProject] = [],
            [ApplicationProject] = [DomainProject],
            [InfrastructureProject] = [ApplicationProject],
            [CompositionProject] = [ApplicationProject, InfrastructureProject],
            [DesktopProject] = [ApplicationProject, CompositionProject],
        };

    /// <summary>
    /// Gets the other projects whose types each project's code may use, its references and what they
    /// expose transitively.
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> LayerDependencies { get; } =
        new Dictionary<string, string[]>
        {
            [DomainProject] = [],
            [ApplicationProject] = [DomainProject],
            [InfrastructureProject] = [ApplicationProject, DomainProject],
            [CompositionProject] = [ApplicationProject, InfrastructureProject, DomainProject],
            [DesktopProject] = [ApplicationProject, CompositionProject, DomainProject],
        };

    /// <summary>
    /// Gets the Application features each feature may depend on: every feature may use the bottom
    /// features, and the edges between the features above them are pinned one by one.
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> FeatureDependencies { get; } =
        new Dictionary<string, string[]>
        {
            ["Algorithms"] = [],
            ["Common"] = [],
            ["FileSystem"] = [],
            ["Manifest"] = [.. BottomFeatures],
            ["Passwords"] = [.. BottomFeatures],
            ["Settings"] = [.. BottomFeatures],
            ["Engine"] = [.. BottomFeatures, "Manifest"],
            ["Backup"] = [.. BottomFeatures, "Engine", "Manifest", "Passwords"],
        };

    /// <summary>
    /// Gets the Application features that declare the ports Infrastructure implements.
    /// </summary>
    internal static string[] InfrastructureApplicationFeatures { get; } =
        ["Algorithms", "FileSystem", "Passwords", "Settings"];

    /// <summary>
    /// Gets the Application features a front end drives the back end through.
    /// </summary>
    internal static string[] DesktopApplicationFeatures { get; } =
        ["Algorithms", "Backup", "Common", "Manifest", "Passwords", "Settings"];

    /// <summary>
    /// Gets the Domain areas the Desktop may use: the algorithm identifiers, never the archive format.
    /// </summary>
    internal static string[] DesktopDomainAreas { get; } = ["Algorithms"];

    /// <summary>
    /// Gets the Desktop folders that hold code and the other Desktop folders each one may depend on. The
    /// Desktop root, the application's composition root, may depend on every folder.
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> DesktopFolderDependencies { get; } =
        new Dictionary<string, string[]>
        {
            ["Animations"] = [],
            ["Assets"] = [],
            ["Behaviors"] = [],
            ["Controls"] = [],
            ["Converters"] = ["Assets", "ViewModels"],
            ["Models"] = [],
            ["Platform"] = ["ViewModels"],
            ["Presentation"] = ["Resources"],
            ["Resources"] = [],
            ["ViewModels"] = ["Models", "Presentation", "Resources"],
            ["Views"] = ["Animations", "Assets", "Behaviors", "Controls", "Converters", "Models", "Resources", "ViewModels"],
        };

    /// <summary>
    /// Gets the Desktop folders whose code is free of Avalonia, so it can run and be tested without a UI.
    /// </summary>
    internal static string[] AvaloniaFreeDesktopFolders { get; } = ["Models", "Presentation", "Resources", "ViewModels"];

    /// <summary>
    /// Qualifies the names of child namespaces with their parent namespace.
    /// </summary>
    /// <param name="parent">The parent namespace, such as <see cref="ApplicationProject"/>.</param>
    /// <param name="children">The child namespace names, such as <c>Engine</c>.</param>
    /// <returns>The full names of the child namespaces.</returns>
    internal static string[] Below(string parent, IEnumerable<string> children)
    {
        return [.. children.Select(child => parent + "." + child)];
    }
}
