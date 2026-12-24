namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// Tells the names a folder listing can report apart from the ones an ordinary path reaches.
/// </summary>
public static class HostFileName
{
    /// <summary>
    /// The root the names are resolved against, which nothing is read from.
    /// </summary>
    private const string ProbeRoot = @"C:\";

    /// <summary>
    /// Determines whether the path of an entry reaches the entry itself.
    /// </summary>
    /// <remarks>
    /// Windows drops the spaces and dots a path ends with and resolves some names, such as <c>NUL</c>, to a
    /// device, yet a folder can hold entries with such names, made by other systems or programs. Opening one
    /// by its path fails or, worse, opens the entry whose name lacks those characters. The check asks the
    /// system itself, because which names are devices depends on its version. A tilde is replaced first: it
    /// makes the system look the name up on disk in case it is a short one.
    /// </remarks>
    /// <param name="name">The name of the entry, as listed.</param>
    /// <returns><see langword="true"/> when the entry can be opened by its path.</returns>
    public static bool IsReachable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        string path = ProbeRoot + name.Replace('~', '_');
        return string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal);
    }
}
