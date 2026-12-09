using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Tools;

/// <summary>
/// One-shot maintenance tool that regenerates the committed fixture archives under
/// <c>TestData/OnDiskFormatArchives</c> and prints the golden key-schedule vectors asserted by
/// <c>OnDiskFormatTests</c>.
/// </summary>
/// <remarks>
/// <para>
/// Every case declares <c>Explicit = true</c> on its <see cref="FactAttribute"/>
/// — xUnit has no class-level form — so a normal <c>dotnet test</c> never runs it: the fixtures
/// exist precisely to detect a change in the on-disk format, so regenerating them on each run
/// would defeat their entire purpose.
/// </para>
/// <para>
/// Run it only when the format is changed <b>deliberately</b>, and treat the resulting diff as the
/// review artifact — a fixture that changes without an intended format change is a data-loss bug:
/// <c>dotnet run --project BackupZCrypt.Test -- -explicit only -class "*OnDiskFormatFixtureGenerator"</c>.
/// </para>
/// <para>
/// That command bypasses <c>dotnet test</c> on purpose and runs the assembly's own xUnit console
/// runner. An explicit test stays unrun however narrowly a filter names it, and only
/// <c>-explicit only</c> selects it, so no filter typo can reach this class by accident.
/// </para>
/// </remarks>
public sealed class OnDiskFormatFixtureGenerator
{
    /// <summary>
    /// The password the fixture archives are created with, which must match the one
    /// <c>OnDiskFormatTests</c> uses.
    /// </summary>
    private const string Password = "Correct-Horse-Battery-Staple-42";

    /// <summary>
    /// Recreates every fixture archive from the same source tree the pinning tests expect.
    /// </summary>
    /// <returns>A task that completes once every fixture has been rewritten.</returns>
    [Fact(Explicit = true)]
    internal async Task RegenerateFixtureArchives()
    {
        foreach (var fixture in OnDiskFormatFixtures.All)
        {
            await RegenerateAsync(fixture);
        }
    }

    /// <summary>
    /// Prints the golden key-schedule vectors to the test output as lowercase hexadecimal strings.
    /// </summary>
    [Fact(Explicit = true)]
    internal void PrintGoldenVectors()
    {
        var salt = OnDiskFormatFixtures.GoldenSalt;

        using var provider = TestHost.CreateProvider();
        var keyDerivationStrategies = provider.GetRequiredService<
            IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>
        >();

        var algorithms = Enum.GetValues<KeyDerivationAlgorithm>();

        Assert.NotEmpty(algorithms);

        foreach (var kdf in algorithms)
        {
            var masterKey = new byte[EncryptionConstants.KeySize / 8];
            keyDerivationStrategies
                .Resolve(kdf)
                .DeriveKey(Password, salt, KeyDerivationPolicy.GetDefault(kdf), masterKey);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{kdf} master key: {Convert.ToHexStringLower(masterKey)}"
            );

            foreach (
                var label in OnDiskFormatFixtures.SubKeyLabels
                    .Select(static entry => entry.Label)
                    .Append(OnDiskFormatFixtures.ChunkHashSubKeyLabel)
            )
            {
                var subKey = new byte[EncryptionConstants.KeySize / 8];
                HKDF.Expand(
                    HashAlgorithmName.SHA256,
                    masterKey,
                    subKey,
                    Encoding.UTF8.GetBytes(label)
                );
                Assert.Equal(EncryptionConstants.KeySize / 8, subKey.Length);
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"  {label}: {Convert.ToHexStringLower(subKey)}"
                );
            }

            CryptographicOperations.ZeroMemory(masterKey);
        }

        var chunkContent = OnDiskFormatFixtures.GoldenChunkContent;
        var chunkHashKey = new byte[EncryptionConstants.KeySize / 8];
        HKDF.Expand(
            HashAlgorithmName.SHA256,
            Convert.FromHexString(OnDiskFormatFixtures.GoldenArgon2idMasterKeyHex),
            chunkHashKey,
            Encoding.UTF8.GetBytes(OnDiskFormatFixtures.ChunkHashSubKeyLabel)
        );
        using var chunkHashMacKey = NSec.Cryptography.Key.Import(
            NSec.Cryptography.MacAlgorithm.Blake2b_256,
            chunkHashKey,
            NSec.Cryptography.KeyBlobFormat.RawSymmetricKey
        );
        var chunkHash = NSec.Cryptography.MacAlgorithm.Blake2b_256.Mac(chunkHashMacKey, chunkContent);
        var encryptionStrategies = provider.GetRequiredService<
            IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>
        >();

        Assert.Equal(EncryptionConstants.ChunkHashSize, chunkHash.Length);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"chunk hash: {Convert.ToHexStringLower(chunkHash)}"
        );

        foreach (var algorithm in Enum.GetValues<EncryptionAlgorithm>())
        {
            var nonce = OnDiskFormatFixtures.GoldenChunkNonce(algorithm);
            using var key = TestKeys.Import(
                algorithm,
                Convert.FromHexString(OnDiskFormatFixtures.GoldenChunkEncryptionKeyHex(algorithm))
            );
            var sealedContent = encryptionStrategies
                .Resolve(algorithm)
                .EncryptToArray(
                    chunkContent,
                    key,
                    nonce,
                    chunkHash
                );

            Assert.Multiple(
                () => Assert.Equal(EncryptionConstants.GetNonceSize(algorithm), nonce.Length),
                () => Assert.Equal(
                    chunkContent.Length + EncryptionConstants.GetTagSize(algorithm),
                    sealedContent.Length
                )
            );

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{algorithm} stored chunk: {Convert.ToHexStringLower([.. nonce, .. sealedContent])}"
            );
        }
    }

    /// <summary>
    /// Rebuilds one fixture archive in place, replacing whatever is currently committed.
    /// </summary>
    /// <param name="fixture">The fixture describing the algorithms and target directory.</param>
    /// <returns>A task that completes once the archive has been written.</returns>
    private static async Task RegenerateAsync(OnDiskFormatFixture fixture)
    {
        var target = Path.Join(OnDiskFormatFixtures.RepositoryTestDataRoot, fixture.Name);

        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        _ = Directory.CreateDirectory(target);

        using var source = new TempDir();
        foreach (var (relativePath, content) in OnDiskFormatFixtures.SourceTree)
        {
            _ = source.WriteText(relativePath, content);
        }

        await using var provider = TestHost.CreateProvider();

        var result = await provider
            .GetRequiredService<IBackupOperations>()
            .CreateAsync(
                new CreateBackupRequest(
                    source.Path,
                    target,
                    Password,
                    Password,
                    fixture.Encryption,
                    fixture.KeyDerivation,
                    fixture.Compression,
                    ProceedOnWarnings: true
                ),
                new RecordingProgress<BackupStatus>(),
                CancellationToken.None
            );

        Assert.True(result.IsSuccess, $"Could not generate the '{fixture.Name}' fixture.");
        TestContext.Current.TestOutputHelper?.WriteLine($"Regenerated {fixture.Name} at {target}");
    }
}
