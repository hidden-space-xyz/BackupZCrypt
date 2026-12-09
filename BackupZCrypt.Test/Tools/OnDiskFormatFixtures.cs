using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Tools;

/// <summary>
/// One committed fixture archive: the algorithm combination it was written with and the directory
/// name it lives under.
/// </summary>
/// <param name="Name">The directory name under <c>TestData/OnDiskFormatArchives</c>.</param>
/// <param name="Encryption">The AEAD cipher the archive was written with.</param>
/// <param name="KeyDerivation">The key derivation function the archive was written with.</param>
/// <param name="Compression">The compression mode applied to chunks before encryption.</param>
public sealed record class OnDiskFormatFixture(
    string Name,
    EncryptionAlgorithm Encryption,
    KeyDerivationAlgorithm KeyDerivation,
    CompressionMode Compression
);

/// <summary>
/// The single definition of everything the on-disk format fixtures are built from, shared by the
/// generator that writes them and the tests that pin them.
/// </summary>
/// <remarks>
/// Keeping the source tree, salt, sub-key labels, and algorithm combinations in one place is what makes
/// the fixtures meaningful: the generator and the assertions cannot drift apart and quietly agree
/// on a format that changed.
/// </remarks>
public static class OnDiskFormatFixtures
{
    /// <summary>
    /// The HKDF context labels that bind each sub-key to one purpose of one cipher, for every cipher
    /// in the order the archive key schedule derives them. These strings are part of the on-disk
    /// format: changing one makes every existing archive undecryptable.
    /// </summary>
    public static readonly (EncryptionAlgorithm Cipher, string Label)[] SubKeyLabels =
    [
        (EncryptionAlgorithm.Aegis256, "BackupZCrypt/v1/aegis-256/chunk-encryption"),
        (EncryptionAlgorithm.Aegis256, "BackupZCrypt/v1/aegis-256/manifest-encryption"),
        (EncryptionAlgorithm.XChaCha20Poly1305, "BackupZCrypt/v1/xchacha20-poly1305/chunk-encryption"),
        (EncryptionAlgorithm.XChaCha20Poly1305, "BackupZCrypt/v1/xchacha20-poly1305/manifest-encryption"),
    ];

    /// <summary>
    /// The HKDF context label that binds the chunk hash sub-key to its purpose, the same whatever
    /// cipher the archive is encrypted with. It is part of the on-disk format: changing it makes the
    /// chunk hashes every existing archive records impossible to reproduce.
    /// </summary>
    public const string ChunkHashSubKeyLabel = "BackupZCrypt/v1/blake2b-256/chunk-hash";

    /// <summary>
    /// The algorithm combinations covered by a committed fixture archive: AEGIS-256 plus Argon2id with
    /// no compression, XChaCha20-Poly1305 plus Argon2id with full compression, AEGIS-256 plus
    /// Argon2id with automatic compression, and XChaCha20-Poly1305 plus scrypt with automatic
    /// compression.
    /// </summary>
    public static readonly OnDiskFormatFixture[] All =
    [
        new(
            "aegis256-argon2-none",
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.None
        ),
        new(
            "xchacha20poly1305-argon2-full",
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.Full
        ),
        new(
            "aegis256-argon2-automatic",
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.Automatic
        ),
        new(
            "xchacha20poly1305-scrypt-automatic",
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Scrypt,
            CompressionMode.Automatic
        ),
    ];

    /// <summary>
    /// The source tree every fixture archive was created from, as relative path and UTF-8 content.
    /// </summary>
    /// <remarks>
    /// It deliberately contains a nested directory (so entry-path portability is covered) and two
    /// files with identical content (so chunk deduplication is exercised). The full fixture stores
    /// every chunk as a Zstandard frame. The automatic fixture compresses every file but the photo,
    /// which is stored as it is because its extension names a format that is already compressed, so
    /// it holds compressed and uncompressed chunks side by side.
    /// </remarks>
    public static readonly (string RelativePath, string Content)[] SourceTree =
    [
        ("root.txt", "root file contents"),
        ("docs/notes.md", "# notes\nsecond line\n"),
        ("docs/sub/deep.txt", "deep file contents"),
        ("duplicate.txt", "root file contents"),
        ("repetitive.log", string.Concat(Enumerable.Repeat("the same line over and over\n", 64))),
        ("photo.jpg", string.Concat(Enumerable.Repeat("not really a photo\n", 64))),
    ];

    /// <summary>
    /// The fixed 16-byte salt the golden key-schedule vectors are derived with, so the expected keys
    /// pin the KDF parameters rather than merely the fact that a key was produced.
    /// </summary>
    public static byte[] GoldenSalt =>
        [.. Enumerable.Range(0, 16).Select(static i => (byte)i)];

    /// <summary>
    /// The Argon2id master key derived from the fixture password over <see cref="GoldenSalt"/> at the
    /// default cost parameters, which every golden sub-key is expanded from.
    /// </summary>
    public const string GoldenArgon2idMasterKeyHex =
        "ca793492139ffad71a517210a071dae3a5f849aecb765bafe4d578f43bcd528a";

    /// <summary>
    /// The scrypt master key derived from the fixture password over <see cref="GoldenSalt"/> at the
    /// default cost parameters. It was computed with an implementation independent of libsodium
    /// (OpenSSL, through Node.js) as the scrypt of RFC 7914 with N = 2^18, r = 8, and p = 1 over the
    /// salt padded with zero bytes to 32, so it pins every part of how scrypt archives derive their key.
    /// </summary>
    public const string GoldenScryptMasterKeyHex =
        "394eb477685ec63dbd669c95d153ff2b205d5f4d2c570a0db54d8547040fed74";

    /// <summary>
    /// The AEGIS-256 chunk encryption sub-key expanded from <see cref="GoldenArgon2idMasterKeyHex"/>,
    /// which the golden AEGIS-256 stored chunk is sealed under.
    /// </summary>
    public const string GoldenAegis256ChunkEncryptionKeyHex =
        "406763c2f1e9d7a17771607a9a4e4bf49cdad5195e209b1a43714e9e93830f3c";

    /// <summary>
    /// The XChaCha20-Poly1305 chunk encryption sub-key expanded from
    /// <see cref="GoldenArgon2idMasterKeyHex"/>, which the golden XChaCha20-Poly1305 stored chunk is
    /// sealed under.
    /// </summary>
    public const string GoldenXChaCha20Poly1305ChunkEncryptionKeyHex =
        "a121eae908227a8e0002d92bd39fbe7cf2b8e1fe4320cffc39e63710f8565a22";

    /// <summary>
    /// The chunk hash sub-key expanded from <see cref="GoldenArgon2idMasterKeyHex"/> under
    /// <see cref="ChunkHashSubKeyLabel"/>, which the golden chunk hash is computed under.
    /// </summary>
    public const string GoldenChunkHashKeyHex =
        "df6417a8fc21109049b8321738a15c204b0620cb8472baba429beb43b5ef43d9";

    /// <summary>
    /// The keyed BLAKE2b-256 hash of <see cref="GoldenChunkContent"/> under
    /// <see cref="GoldenChunkHashKeyHex"/>: the hash a manifest records for the golden chunk, and the
    /// associated data its stored bytes are authenticated against.
    /// </summary>
    public const string GoldenChunkHashHex =
        "93fed79961382903adf52e316465967994a84012d0313732cbc7b92d049dbb8b";

    /// <summary>
    /// The golden chunk as AEGIS-256 stores it: the cipher's <see cref="GoldenChunkNonce"/> followed by
    /// <see cref="GoldenChunkContent"/> encrypted under <see cref="GoldenAegis256ChunkEncryptionKeyHex"/>
    /// and authenticated against <see cref="GoldenChunkHashHex"/>. It pins the cipher's stored chunk
    /// layout: where the nonce sits, how long the nonce and the tag are, and what the associated data is.
    /// </summary>
    public const string GoldenAegis256StoredChunkHex =
        "a0a1a2a3a4a5a6a7a8a9aaabacadaeafb0b1b2b3b4b5b6b7b8b9babbbcbdbebfd5648c44ccc9700eeac8d7a345d0794ba77a6b16c73e3d58509efea13424a1e66ac46207dfebbdb32628cfa39424c145852e4cec7866c07348";

    /// <summary>
    /// The golden chunk as XChaCha20-Poly1305 stores it under
    /// <see cref="GoldenXChaCha20Poly1305ChunkEncryptionKeyHex"/>, built and pinning the same way as
    /// <see cref="GoldenAegis256StoredChunkHex"/>.
    /// </summary>
    public const string GoldenXChaCha20Poly1305StoredChunkHex =
        "a0a1a2a3a4a5a6a7a8a9aaabacadaeafb0b1b2b3b4b5b6b7d0b760d2f3eed9998c489a8552e3648c1210a278ff32509855bb1eb8410ea29d3339023aad9695d31d";

    /// <summary>
    /// Gets the golden chunk encryption sub-key of a cipher.
    /// </summary>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The sub-key as lowercase hexadecimal.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> has no golden sub-key.</exception>
    public static string GoldenChunkEncryptionKeyHex(EncryptionAlgorithm algorithm) =>
        algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => GoldenAegis256ChunkEncryptionKeyHex,
            EncryptionAlgorithm.XChaCha20Poly1305 => GoldenXChaCha20Poly1305ChunkEncryptionKeyHex,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
        };

    /// <summary>
    /// The fixed chunk payload the golden chunk hash and stored bytes are computed over.
    /// </summary>
    public static byte[] GoldenChunkContent => "BackupZCrypt golden chunk"u8.ToArray();

    /// <summary>
    /// Gets the fixed nonce a golden stored chunk is sealed under: the bytes counting up from
    /// <c>0xA0</c>, as many as the cipher's nonce holds. A real sealing draws its nonce at random;
    /// fixing it here is what makes the stored bytes reproducible.
    /// </summary>
    /// <param name="algorithm">The cipher the chunk is sealed with.</param>
    /// <returns>The nonce.</returns>
    public static byte[] GoldenChunkNonce(EncryptionAlgorithm algorithm) =>
        [.. Enumerable.Range(0xA0, EncryptionConstants.GetNonceSize(algorithm)).Select(static i => (byte)i)];

    /// <summary>
    /// Gets the repository root, located by walking up from the test assembly to the solution file.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">No ancestor directory contains the solution file.</exception>
    public static string RepositoryRoot => FindRepositoryRoot();

    /// <summary>
    /// Gets the committed fixture root inside the source tree, used by the generator to overwrite
    /// the archives in place.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">The repository root could not be located.</exception>
    public static string RepositoryTestDataRoot =>
        Path.Join(RepositoryRoot, "BackupZCrypt.Test", "TestData", "OnDiskFormatArchives");

    /// <summary>
    /// Gets the fixture root copied next to the test assembly, used by the pinning tests at run time.
    /// </summary>
    public static string DeployedTestDataRoot =>
        Path.Join(AppContext.BaseDirectory, "TestData", "OnDiskFormatArchives");

    /// <summary>
    /// Walks up from the test assembly location until it finds the directory holding the solution file.
    /// </summary>
    /// <returns>The absolute path of the repository root.</returns>
    /// <exception cref="DirectoryNotFoundException">No ancestor directory contains the solution file.</exception>
    private static string FindRepositoryRoot()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            if (File.Exists(Path.Join(directory.FullName, "BackupZCrypt.sln")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate BackupZCrypt.sln above " + AppContext.BaseDirectory
        );
    }
}
