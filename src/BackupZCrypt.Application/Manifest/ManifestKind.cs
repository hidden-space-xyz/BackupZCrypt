namespace BackupZCrypt.Application.Manifest;

/// <summary>
/// Describes what was found at the location a user picked as a backup.
/// </summary>
public enum ManifestKind
{
    /// <summary>
    /// The folder exists but holds no manifest.
    /// </summary>
    Missing = 0,

    /// <summary>
    /// A chunked manifest whose document is AEAD-encrypted behind an unencrypted preamble, so a
    /// password is required to read it.
    /// </summary>
    Encrypted = 1,

    /// <summary>
    /// A manifest exists but is empty or truncated.
    /// </summary>
    Damaged = 2,

    /// <summary>
    /// A manifest exists but is written in a format, or names an algorithm, this version cannot open.
    /// </summary>
    Unsupported = 3,

    /// <summary>
    /// Nothing exists at the path.
    /// </summary>
    PathNotFound = 4,

    /// <summary>
    /// The path names a file rather than the backup folder.
    /// </summary>
    NotADirectory = 5,

    /// <summary>
    /// A manifest exists but could not be read, usually because another program holds it or access to it is
    /// denied, which says nothing about its content.
    /// </summary>
    Unreadable = 6,
}
