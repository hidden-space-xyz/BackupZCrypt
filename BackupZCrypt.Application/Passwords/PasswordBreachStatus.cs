namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Reports whether a password appears in a public corpus of passwords exposed in data breaches.
/// </summary>
public enum PasswordBreachStatus
{
    /// <summary>
    /// The check could not be completed, so whether the password was breached is unknown. This is the
    /// default value, so a status that was never set does not read as safe.
    /// </summary>
    Unavailable = 0,

    /// <summary>
    /// The password does not appear in the corpus.
    /// </summary>
    NotBreached = 1,

    /// <summary>
    /// The password appears in the corpus and must not be used.
    /// </summary>
    Breached = 2,
}
