namespace BackupZCrypt.Test.Common;

/// <summary>
/// Locates the repository and the project folders inside it, for the tests that read the source tree
/// and the generator that rewrites the committed format fixtures.
/// </summary>
/// <remarks>
/// The application projects live under <c>src</c> and the test project under <c>tests</c>; keeping
/// that layout in one place means moving a project touches this class instead of every test that
/// reads its files.
/// </remarks>
public static class RepositoryLayout
{
    /// <summary>
    /// The name of the test project, which is also its folder name under <c>tests</c>.
    /// </summary>
    public const string TestProject = "BackupZCrypt.Test";

    /// <summary>
    /// The folder below the repository root that holds the application projects.
    /// </summary>
    private const string SourceFolder = "src";

    /// <summary>
    /// The folder below the repository root that holds the test project.
    /// </summary>
    private const string TestsFolder = "tests";

    /// <summary>
    /// The solution file that marks the repository root.
    /// </summary>
    private const string SolutionFile = "BackupZCrypt.sln";

    /// <summary>
    /// Gets the repository root, located by walking up from the test assembly to the solution file.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">No ancestor directory contains the solution file.</exception>
    public static string Root => FindRoot();

    /// <summary>
    /// Gets the folder of a project: <see cref="TestProject"/> under <c>tests</c>, every other
    /// project under <c>src</c>.
    /// </summary>
    /// <param name="project">The project name, which is also its folder name.</param>
    /// <returns>The full path of the project folder.</returns>
    /// <exception cref="DirectoryNotFoundException">The repository root could not be located.</exception>
    public static string ProjectDirectory(string project) =>
        Path.Join(Root, project == TestProject ? TestsFolder : SourceFolder, project);

    /// <summary>
    /// Walks up from the test assembly location until it finds the directory holding the solution file.
    /// </summary>
    /// <returns>The absolute path of the repository root.</returns>
    /// <exception cref="DirectoryNotFoundException">No ancestor directory contains the solution file.</exception>
    private static string FindRoot()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            if (File.Exists(Path.Join(directory.FullName, SolutionFile)))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate " + SolutionFile + " above " + AppContext.BaseDirectory
        );
    }
}
