using System.Buffers;
using System.Security.Cryptography;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Recognizes the names of the files and folders this program writes into a backup folder, so cleanup
/// only ever touches its own files and a create can tell a folder holding a backup from one holding
/// user data.
/// </summary>
public static class BackupLayout
{
    /// <summary>
    /// The number of hexadecimal characters in a pack name: 128 random bits.
    /// </summary>
    private const int PackNameHexLength = 32;

    /// <summary>
    /// The number of hexadecimal characters in the random part of a temporary file name.
    /// </summary>
    private const int TemporaryNameHexLength = 24;

    /// <summary>
    /// The characters a pack name is spelled with.
    /// </summary>
    private static readonly SearchValues<char> LowercaseHexDigits = SearchValues.Create("0123456789abcdef");

    /// <summary>
    /// Creates a fresh random pack name of the shape <see cref="IsPackName"/> accepts.
    /// </summary>
    /// <remarks>
    /// The name is drawn at random rather than derived from what the pack holds, so it reveals
    /// nothing about its contents.
    /// </remarks>
    /// <returns>The pack name, without a directory or extension.</returns>
    public static string NewPackName()
    {
        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(PackNameHexLength / 2));
    }

    /// <summary>
    /// Determines whether a manifest names a pack in the only form this program writes: lowercase
    /// hexadecimal of the expected length, so a crafted name can never steer a path out of the
    /// chunks directory.
    /// </summary>
    /// <param name="packName">The pack name to test.</param>
    /// <returns><see langword="true"/> for a well-formed pack name.</returns>
    public static bool IsPackName(string? packName)
    {
        return packName is { Length: PackNameHexLength }
            && !packName.AsSpan().ContainsAnyExcept(LowercaseHexDigits);
    }

    /// <summary>
    /// Resolves the full path of a pack file inside a backup's chunks directory.
    /// </summary>
    /// <param name="chunksDirectory">The directory pack files live in.</param>
    /// <param name="packName">The pack name the manifest records.</param>
    /// <returns>The path of the pack file.</returns>
    public static string PackFilePath(string chunksDirectory, string packName)
    {
        return Path.Join(chunksDirectory, packName + BackupConstants.AppFileExtension);
    }

    /// <summary>
    /// Determines whether a name is that of a pack file.
    /// </summary>
    /// <param name="fileName">The file name to test.</param>
    /// <returns><see langword="true"/> for a pack file name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fileName"/> is <see langword="null"/>.</exception>
    public static bool IsPackFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        return fileName.Length == PackNameHexLength + BackupConstants.AppFileExtension.Length
            && fileName.EndsWith(BackupConstants.AppFileExtension, StringComparison.OrdinalIgnoreCase)
            && IsHex(fileName.AsSpan(0, PackNameHexLength));
    }

    /// <summary>
    /// Determines whether a name is that of a pack file verification set aside as damaged.
    /// </summary>
    /// <param name="fileName">The file name to test.</param>
    /// <returns><see langword="true"/> for a quarantined pack file name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fileName"/> is <see langword="null"/>.</exception>
    public static bool IsQuarantinedPackFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        return fileName.EndsWith(BackupConstants.QuarantineExtension, StringComparison.OrdinalIgnoreCase)
            && IsPackFileName(fileName[..^BackupConstants.QuarantineExtension.Length]);
    }

    /// <summary>
    /// Determines whether a name is that of a temporary file written before an atomic rename.
    /// </summary>
    /// <param name="fileName">The file name to test.</param>
    /// <returns><see langword="true"/> for a temporary file name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fileName"/> is <see langword="null"/>.</exception>
    public static bool IsTemporaryFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        return fileName.Length == 1 + TemporaryNameHexLength + BackupConstants.TemporaryFileExtension.Length
            && fileName[0] is '.'
            && fileName.EndsWith(BackupConstants.TemporaryFileExtension, StringComparison.OrdinalIgnoreCase)
            && IsHex(fileName.AsSpan(1, TemporaryNameHexLength));
    }

    /// <summary>
    /// Creates a fresh random name of the shape <see cref="IsTemporaryFileName"/> recognizes, for a
    /// file written beside its target before an atomic rename.
    /// </summary>
    /// <returns>The temporary file name, without a directory.</returns>
    public static string NewTemporaryFileName()
    {
        var randomPart = RandomNumberGenerator.GetBytes(TemporaryNameHexLength / 2);

        try
        {
            return "." + Convert.ToHexStringLower(randomPart) + BackupConstants.TemporaryFileExtension;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(randomPart);
        }
    }

    /// <summary>
    /// Determines whether every character is a hexadecimal digit.
    /// </summary>
    /// <param name="value">The characters to test.</param>
    /// <returns><see langword="true"/> when every character is hexadecimal.</returns>
    private static bool IsHex(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
