using BackupZCrypt.Application.Backup;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.TestUtilities.Hosting;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.IntegrationTests.Tools;

/// <summary>
/// Rewrites the committed on-disk format archives in the source tree, with the production key
/// derivation, from <see cref="OnDiskFormatFixtures"/>. It is explicit, so no ordinary run regenerates
/// the fixtures whose whole purpose is to catch a format change; run it only for a deliberate format
/// change and review the diff:
/// <c>dotnet run --project tests/BackupZCrypt.IntegrationTests -- -explicit only -class "*OnDiskFormatFixtureGenerator"</c>.
/// </summary>
public sealed class OnDiskFormatFixtureGenerator
{
    [Fact(Explicit = true)]
    internal async Task RegenerateFixtureArchives()
    {
        foreach (var fixture in OnDiskFormatFixtures.All)
        {
            await RegenerateAsync(fixture);
        }
    }

    private static async Task RegenerateAsync(OnDiskFormatFixture fixture)
    {
        var target = Path.Join(OnDiskFormatFixtures.RepositoryRoot, fixture.Name);

        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        using var source = new TemporaryDirectory();
        OnDiskFormatFixtures.WriteSourceTree(source.FullPath);

        await using var services = TestServices.CreateProvider(static services => services.UseRealKeyDerivation());

        var created = (
            await services
                .GetRequiredService<IBackupOperations>()
                .CreateAsync(
                    new CreateBackupRequest(
                        source.FullPath,
                        target,
                        OnDiskFormatFixtures.Password,
                        OnDiskFormatFixtures.Password,
                        fixture.Encryption,
                        fixture.KeyDerivation,
                        fixture.Compression,
                        ProceedOnWarnings: true
                    ),
                    null,
                    TestContext.Current.CancellationToken
                )
        ).Completed();

        Assert.Equal(OnDiskFormatFixtures.SourceTree.Length, created.ProcessedFiles);
        TestContext.Current.TestOutputHelper?.WriteLine($"Regenerated {fixture.Name} at {target}");
    }
}
