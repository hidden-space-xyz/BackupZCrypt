namespace BackupZCrypt.TestUtilities.Data;

/// <summary>
/// Passwords for test archives. None of them protects anything real.
/// </summary>
public static class TestPasswords
{
    /// <summary>
    /// A long passphrase the strength estimator rates highly, so creating a backup with it raises no
    /// weak-password warning.
    /// </summary>
    public const string Strong = "Quartz-Meadow-Lantern-7319-Orbit!";

    /// <summary>
    /// A second strong passphrase, for opening an archive with the wrong password.
    /// </summary>
    public const string OtherStrong = "Velvet-Harbor-Signal-4826-Drift?";

    /// <summary>
    /// A password long enough to be accepted but weak enough to raise the weak-password warning.
    /// </summary>
    public const string Weak = "password";
}
