using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.IntegrationTests.Tools;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.Format;

/// <summary>
/// Opens the archives committed under <c>TestData/OnDiskFormatArchives</c> with the production key
/// derivation, so any change that stops this version reading an archive an earlier version wrote fails here.
/// </summary>
public sealed class OnDiskFormatCompatibilityTests
{
    private const string WrongPassword = "Correct-Horse-Battery-Staple-43";

    /// <summary>
    /// Gets the name of every committed fixture.
    /// </summary>
    public static TheoryData<string> FixtureNames => new(OnDiskFormatFixtures.All.Select(static fixture => fixture.Name));

    /// <summary>
    /// Gets one committed fixture for each key derivation function, enough to show a wrong password is
    /// refused by each without paying for a slow derivation per fixture.
    /// </summary>
    public static TheoryData<string> OneFixturePerKeyDerivation =>
        new(OnDiskFormatFixtures.All.GroupBy(static fixture => fixture.KeyDerivation).Select(static group => group.First().Name));

    [Theory]
    [MemberData(nameof(FixtureNames))]
    internal async Task CommittedArchiveRestoresToExactlyItsSourceTree(string name)
    {
        using var workspace = OpenFixture(name);
        OnDiskFormatFixtures.WriteSourceTree(workspace.SourcePath);

        var restored = (await workspace.RestoreAsync(workspace.RestoreRequest(password: OnDiskFormatFixtures.Password))).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(OnDiskFormatFixtures.SourceTree.Length, restored.TotalFiles),
            () => Assert.Equal(OnDiskFormatFixtures.SourceTree.Length, restored.ProcessedFiles),
            () => Assert.Equal(OnDiskFormatFixtures.SourceTreeBytes, restored.TotalBytes),
            () => Assert.Empty(restored.Errors),
            () => Assert.Empty(restored.Warnings)
        );
    }

    [Theory]
    [MemberData(nameof(FixtureNames))]
    internal async Task CommittedArchiveVerifiesIntactAndIsLeftUnchanged(string name)
    {
        using var workspace = OpenFixture(name);
        var before = workspace.BackupSnapshot();

        var verified = (await workspace.VerifyAsync(workspace.VerifyRequest(OnDiskFormatFixtures.Password))).Completed();

        Assert.Multiple(
            () => Assert.Equal(OnDiskFormatFixtures.SourceTree.Length, verified.TotalFiles),
            () => Assert.Equal(OnDiskFormatFixtures.SourceTree.Length, verified.ProcessedFiles),
            () => Assert.Equal(OnDiskFormatFixtures.SourceTreeBytes, verified.TotalBytes),
            () => Assert.Empty(verified.Errors),
            () => Assert.Empty(verified.Warnings)
        );
        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
    }

    [Theory]
    [MemberData(nameof(FixtureNames))]
    internal async Task CommittedArchiveRecordsTheAlgorithmsAndLayoutItWasWrittenWith(string name)
    {
        var fixture = OnDiskFormatFixtures.Named(name);
        using var workspace = OpenFixture(name);

        var manifest = await workspace.ReadManifestAsync(OnDiskFormatFixtures.Password);

        var files = manifest.Files.ToDictionary(static file => file.OriginalPath, StringComparer.Ordinal);
        var packs = manifest.Files.SelectMany(static file => file.Chunks).Select(static chunk => chunk.Pack).Distinct().ToList();

        Assert.Multiple(
            () => Assert.Equal(
                new ManifestHeader(
                    fixture.Encryption,
                    fixture.KeyDerivation,
                    KeyDerivationPolicy.GetDefault(fixture.KeyDerivation),
                    fixture.Compression
                ),
                manifest.Header
            ),
            () => Assert.Equal(
                OnDiskFormatFixtures.SourceTree.Select(static file => file.RelativePath).Order(StringComparer.Ordinal),
                manifest.Files.Select(static file => file.OriginalPath)
            ),
            () => Assert.Empty(manifest.Directories ?? []),
            () => Assert.All(
                OnDiskFormatFixtures.SourceTree,
                file => Assert.Equal(Encoding.UTF8.GetByteCount(file.Content), files[file.RelativePath].TotalSize)
            ),
            () => Assert.Equal(files["root.txt"].Chunks, files["duplicate.txt"].Chunks),
            () => Assert.Equal([BackupLayout.PackFilePath(workspace.ChunksPath, Assert.Single(packs))], workspace.PackFiles()),
            () => Assert.All(
                manifest.Files,
                file => Assert.All(
                    file.Chunks,
                    chunk => Assert.Equal(ExpectedCompressed(fixture.Compression, file.OriginalPath), chunk.Compressed)
                )
            )
        );
    }

    [Theory]
    [MemberData(nameof(OneFixturePerKeyDerivation))]
    internal async Task CommittedArchiveRefusesAWrongPasswordWithoutWritingAnything(string name)
    {
        using var workspace = OpenFixture(name);
        var before = workspace.BackupSnapshot();

        var restore = await workspace.RestoreAsync(workspace.RestoreRequest(password: WrongPassword));
        var verify = await workspace.VerifyAsync(workspace.VerifyRequest(WrongPassword));

        Assert.Multiple(
            () => Assert.Equal(["InvalidPassword"], restore.FailureMessages()),
            () => Assert.Equal(["VerifyInvalidPassword"], verify.FailureMessages()),
            () => Assert.False(Directory.Exists(workspace.RestorePath))
        );
        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
    }

    private static BackupWorkspace OpenFixture(string name)
    {
        BackupWorkspace workspace = new(static services => services.UseMemoizedRealKeyDerivation());
        OnDiskFormatFixtures.CopyDeployed(OnDiskFormatFixtures.Named(name), workspace.BackupPath);
        return workspace;
    }

    private static bool ExpectedCompressed(CompressionMode mode, string path)
    {
        return mode switch
        {
            CompressionMode.None => false,
            CompressionMode.Full => true,
            _ => path is not "photo.jpg",
        };
    }
}
