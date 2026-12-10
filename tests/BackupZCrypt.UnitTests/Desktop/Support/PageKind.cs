namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Names one of the four operation pages.
/// </summary>
internal enum PageKind
{
    /// <summary>
    /// The create-backup page.
    /// </summary>
    Create,

    /// <summary>
    /// The update-backup page.
    /// </summary>
    Update,

    /// <summary>
    /// The restore-backup page.
    /// </summary>
    Restore,

    /// <summary>
    /// The verify-backup page.
    /// </summary>
    Verify,
}
