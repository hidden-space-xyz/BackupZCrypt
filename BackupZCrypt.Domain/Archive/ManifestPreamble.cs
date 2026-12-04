using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// A chunked manifest file parsed into its parts: the unencrypted 54-byte header (signature, format
/// version, algorithm, key derivation, master salt, and key check value) that doubles as AEAD
/// associated data, the nonce, and the ciphertext. The signature and the format version are not
/// carried here: a preamble only exists for a manifest written in the format this version reads.
/// </summary>
/// <param name="Algorithm">The encryption algorithm that protects the manifest payload.</param>
/// <param name="KeyDerivation">The key derivation algorithm used to derive the manifest key.</param>
/// <param name="MasterSalt">The master salt bound into the preamble as associated data.</param>
/// <param name="KeyCheck">
/// The key check value of the master key the manifest was written with, which
/// <see cref="ArchiveKeys.Matches"/> compares against before the payload is decrypted.
/// </param>
/// <param name="Nonce">The nonce used to encrypt the manifest payload.</param>
/// <param name="EncryptedPayload">The AEAD-encrypted manifest document with its tag appended.</param>
public sealed record class ManifestPreamble(
    EncryptionAlgorithm Algorithm,
    KeyDerivationAlgorithm KeyDerivation,
    byte[] MasterSalt,
    byte[] KeyCheck,
    byte[] Nonce,
    byte[] EncryptedPayload
);
