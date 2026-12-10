namespace BackupZCrypt.TestUtilities.Repository;

/// <summary>
/// Locates the repository checkout the tests were built from, for the few tests that read the source tree.
/// </summary>
public static class RepositoryLayout
{
    private const string SolutionFileName = "BackupZCrypt.slnx";

    private static readonly Lazy<string> Root = new(FindRoot);

    /// <summary>
    /// Gets the absolute path of the repository root, the directory that holds the solution file.
    /// </summary>
    public static string RootPath => Root.Value;

    /// <summary>
    /// Gets the absolute path of the directory that holds the shipping projects.
    /// </summary>
    public static string SourcePath => Path.Join(RootPath, "src");

    /// <summary>
    /// Gets the absolute path of the directory that holds the test projects.
    /// </summary>
    public static string TestsPath => Path.Join(RootPath, "tests");

    /// <summary>
    /// Gets the absolute path of a shipping project's directory.
    /// </summary>
    /// <param name="projectName">The project name, such as <c>BackupZCrypt.Desktop</c>.</param>
    /// <returns>The directory path.</returns>
    public static string SourceProjectPath(string projectName)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectName);
        return Path.Join(SourcePath, projectName);
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Join(directory.FullName, SolutionFileName)))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException(
            $"No {SolutionFileName} was found above {AppContext.BaseDirectory}; the tests must run from a build of the repository."
        );
    }
}
