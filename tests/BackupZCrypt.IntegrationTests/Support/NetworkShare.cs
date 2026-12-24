namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Reaches a local folder through the network, by the administrative share Windows makes for its drive.
/// </summary>
internal static class NetworkShare
{
    /// <summary>
    /// Expresses a local folder as a path on a network share, or skips the test when the system does not
    /// share its drives with the current user.
    /// </summary>
    /// <param name="directoryPath">The local folder.</param>
    /// <returns>The path of the folder on the share.</returns>
    internal static string OfOrSkip(string directoryPath)
    {
        string share = @"\\localhost\" + directoryPath[0] + "$" + directoryPath[2..];

        Assert.SkipUnless(OperatingSystem.IsWindows() && Directory.Exists(share), "The system does not share its drives.");
        return share;
    }
}
