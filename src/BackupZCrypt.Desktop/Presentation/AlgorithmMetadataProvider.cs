using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Desktop.Presentation;

/// <summary>
/// Maps encryption, key-derivation, and compression enum values to their localized display text.
/// </summary>
/// <remarks>
/// Presentation text belongs entirely to the Desktop layer, so the strategy implementations in Infrastructure
/// carry no display name, summary, or description of their own. The members are grouped by overload rather
/// than by algorithm family so every <c>GetName</c>, <c>GetSummary</c>, and <c>GetDescription</c> sits next
/// to its siblings.
/// </remarks>
internal static class AlgorithmMetadataProvider
{
    /// <summary>
    /// Gets the localized display name for an encryption algorithm.
    /// </summary>
    /// <param name="id">The encryption algorithm.</param>
    /// <returns>The localized name, or an empty string when the value is not a known algorithm.</returns>
    public static string GetName(EncryptionAlgorithm id)
    {
        return id switch
        {
            EncryptionAlgorithm.Aegis256 => Strings.Aegis256DisplayName,
            EncryptionAlgorithm.XChaCha20Poly1305 => Strings.XChaCha20Poly1305DisplayName,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Gets the localized display name for a key-derivation algorithm.
    /// </summary>
    /// <param name="id">The key-derivation algorithm.</param>
    /// <returns>The localized name, or an empty string when the value is not a known algorithm.</returns>
    public static string GetName(KeyDerivationAlgorithm id)
    {
        return id switch
        {
            KeyDerivationAlgorithm.Argon2id => Strings.Argon2idDisplayName,
            KeyDerivationAlgorithm.Scrypt => Strings.ScryptDisplayName,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Gets the localized display name for a compression mode.
    /// </summary>
    /// <param name="id">The compression mode.</param>
    /// <returns>The localized name, or the "no compression" name when the value is not a known mode.</returns>
    public static string GetName(CompressionMode id)
    {
        return id switch
        {
            CompressionMode.Full => Strings.FullCompressionName,
            CompressionMode.Automatic => Strings.AutomaticCompressionName,
            _ => Strings.NoneCompressionName,
        };
    }

    /// <summary>
    /// Gets the localized short summary for an encryption algorithm.
    /// </summary>
    /// <param name="id">The encryption algorithm.</param>
    /// <returns>The localized summary, or an empty string when the value is not a known algorithm.</returns>
    public static string GetSummary(EncryptionAlgorithm id)
    {
        return id switch
        {
            EncryptionAlgorithm.Aegis256 => Strings.Aegis256Summary,
            EncryptionAlgorithm.XChaCha20Poly1305 => Strings.XChaCha20Poly1305Summary,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Gets the localized short summary for a key-derivation algorithm.
    /// </summary>
    /// <param name="id">The key-derivation algorithm.</param>
    /// <returns>The localized summary, or an empty string when the value is not a known algorithm.</returns>
    public static string GetSummary(KeyDerivationAlgorithm id)
    {
        return id switch
        {
            KeyDerivationAlgorithm.Argon2id => Strings.Argon2idSummary,
            KeyDerivationAlgorithm.Scrypt => Strings.ScryptSummary,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Gets the localized short summary for a compression mode.
    /// </summary>
    /// <param name="id">The compression mode.</param>
    /// <returns>The localized summary, or the "no compression" summary when the value is not a known mode.</returns>
    public static string GetSummary(CompressionMode id)
    {
        return id switch
        {
            CompressionMode.Full => Strings.FullCompressionSummary,
            CompressionMode.Automatic => Strings.AutomaticCompressionSummary,
            _ => Strings.NoneCompressionSummary,
        };
    }

    /// <summary>
    /// Gets the localized full description for an encryption algorithm.
    /// </summary>
    /// <param name="id">The encryption algorithm.</param>
    /// <returns>The localized description, or an empty string when the value is not a known algorithm.</returns>
    public static string GetDescription(EncryptionAlgorithm id)
    {
        return id switch
        {
            EncryptionAlgorithm.Aegis256 => Strings.Aegis256Description,
            EncryptionAlgorithm.XChaCha20Poly1305 => Strings.XChaCha20Poly1305Description,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Gets the localized full description for a key-derivation algorithm.
    /// </summary>
    /// <param name="id">The key-derivation algorithm.</param>
    /// <returns>The localized description, or an empty string when the value is not a known algorithm.</returns>
    public static string GetDescription(KeyDerivationAlgorithm id)
    {
        return id switch
        {
            KeyDerivationAlgorithm.Argon2id => Strings.Argon2idDescription,
            KeyDerivationAlgorithm.Scrypt => Strings.ScryptDescription,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Gets the localized full description for a compression mode.
    /// </summary>
    /// <param name="id">The compression mode.</param>
    /// <returns>The localized description, or the "no compression" description when the value is not a known mode.</returns>
    public static string GetDescription(CompressionMode id)
    {
        return id switch
        {
            CompressionMode.Full => Strings.FullCompressionDescription,
            CompressionMode.Automatic => Strings.AutomaticCompressionDescription,
            _ => Strings.NoneCompressionDescription,
        };
    }
}
