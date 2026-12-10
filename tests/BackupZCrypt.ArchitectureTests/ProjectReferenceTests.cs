using System.Xml.Linq;

using BackupZCrypt.TestUtilities.Repository;

using static BackupZCrypt.ArchitectureTests.Support.ArchitectureMap;

namespace BackupZCrypt.ArchitectureTests;

/// <summary>
/// Pins the project references, which bound what each project can use at all, to the graph AGENTS.md documents.
/// </summary>
public sealed class ProjectReferenceTests
{
    /// <summary>
    /// The test project every other test project may share fixtures through.
    /// </summary>
    private const string TestUtilities = "BackupZCrypt.TestUtilities";

    /// <summary>
    /// Gets the shipping projects.
    /// </summary>
    public static TheoryData<string> SourceProjects => [.. ProjectReferences.Keys];

    [Fact]
    internal void SourceHoldsExactlyTheDocumentedProjects()
    {
        var projects = Directory
            .EnumerateFiles(RepositoryLayout.SourcePath, "*.csproj", SearchOption.AllDirectories)
            .Select(static path => Path.GetFileNameWithoutExtension(path))
            .Order(StringComparer.Ordinal);

        Assert.Equal(ProjectReferences.Keys.Order(StringComparer.Ordinal), projects);
    }

    [Theory]
    [MemberData(nameof(SourceProjects))]
    internal void SourceProjectReferencesExactlyTheDocumentedProjects(string project)
    {
        var references = ReferencedProjects(Path.Join(RepositoryLayout.SourceProjectPath(project), project + ".csproj"));

        Assert.Equal(ProjectReferences[project].Order(StringComparer.Ordinal), references);
    }

    [Fact]
    internal void TestProjectsShareCodeOnlyThroughTestUtilities()
    {
        var testProjects = Directory
            .EnumerateFiles(RepositoryLayout.TestsPath, "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(static path => Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal);
        var edges = testProjects
            .SelectMany(project => ReferencedProjects(project.Value).Select(reference => (From: project.Key, To: reference)))
            .Where(edge => testProjects.ContainsKey(edge.To))
            .ToList();

        Assert.NotEmpty(edges);
        Assert.All(edges, static edge => Assert.Equal(TestUtilities, edge.To));
    }

    /// <summary>
    /// Reads the names of the projects a project file references.
    /// </summary>
    /// <param name="projectFile">The project file.</param>
    /// <returns>The referenced project names, ordered.</returns>
    private static IReadOnlyList<string> ReferencedProjects(string projectFile)
    {
        return
        [
            .. XDocument
                .Load(projectFile)
                .Descendants("ProjectReference")
                .Select(static reference => (string?)reference.Attribute("Include"))
                .OfType<string>()
                .Select(static include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/')))
                .Order(StringComparer.Ordinal),
        ];
    }
}
