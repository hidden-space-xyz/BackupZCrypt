using System.Buffers.Binary;

using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.IntegrationTests.Tools;

namespace BackupZCrypt.IntegrationTests.Format;

/// <summary>
/// Classifies folders a user might pick as an archive, on the real file system, through
/// <see cref="Application.Backup.IBackupOperations.DetectManifestKindAsync"/>.
/// </summary>
public sealed class ManifestKindDetectionTests
{
    /// <summary>
    /// Gets the name of every committed fixture.
    /// </summary>
    public static TheoryData<string> FixtureNames => [.. OnDiskFormatFixtures.All.Select(static fixture => fixture.Name)];

    [Theory]
    [MemberData(nameof(FixtureNames))]
    internal async Task CommittedArchiveIsDetectedAsEncrypted(string name)
    {
        using var workspace = new BackupWorkspace();
        OnDiskFormatFixtures.CopyDeployed(OnDiskFormatFixtures.Named(name), workspace.BackupPath);

        Assert.Equal(ManifestKind.Encrypted, await workspace.Operations.DetectManifestKindAsync(workspace.BackupPath, BackupWorkspace.Token));
    }

    [Theory]
    [InlineData("intact", ManifestKind.Encrypted)]
    [InlineData("empty", ManifestKind.Damaged)]
    [InlineData("shorter-than-identification", ManifestKind.Damaged)]
    [InlineData("identification-only", ManifestKind.Damaged)]
    [InlineData("foreign-signature", ManifestKind.Unsupported)]
    [InlineData("newer-format-version", ManifestKind.Unsupported)]
    [InlineData("unknown-cipher", ManifestKind.Unsupported)]
    [InlineData("unknown-key-derivation", ManifestKind.Unsupported)]
    [InlineData("cost-beyond-accepted-range", ManifestKind.Unsupported)]
    internal async Task ManifestContentIsClassified(string shape, ManifestKind expected)
    {
        using var workspace = new BackupWorkspace();
        OnDiskFormatFixtures.CopyDeployed(OnDiskFormatFixtures.All[0], workspace.BackupPath);
        var manifest = await File.ReadAllBytesAsync(workspace.ManifestPath, BackupWorkspace.Token);

        var shaped = shape switch
        {
            "intact" => manifest,
            "empty" => [],
            "shorter-than-identification" => manifest[..(ManifestCodec.IdentificationSize - 1)],
            "identification-only" => manifest[..ManifestCodec.IdentificationSize],
            "foreign-signature" => With(manifest, 0, (byte)'Z'),
            "newer-format-version" => With(manifest, 3, ManifestCodec.FormatVersion + 1),
            "unknown-cipher" => With(manifest, 4, 0x7F),
            "unknown-key-derivation" => With(manifest, 5, 0x7F),
            "cost-beyond-accepted-range" => WithIterations(manifest, KeyDerivationPolicy.Argon2idMaximumIterations + 1),
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null),
        };
        await File.WriteAllBytesAsync(workspace.ManifestPath, shaped, BackupWorkspace.Token);

        Assert.Equal(expected, await workspace.Operations.DetectManifestKindAsync(workspace.BackupPath, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task ManifestHeldByAnotherProgramIsReportedAsInUseAndNotAsDamaged()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSourceText("a.txt", "content");
        _ = (await workspace.CreateAsync()).Completed();

        await using (new FileStream(workspace.ManifestPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(ManifestKind.Unreadable, await workspace.Operations.DetectManifestKindAsync(workspace.BackupPath, BackupWorkspace.Token));
            Assert.Equal(["ManifestUnreadableFormat(ReasonFileInUse)"], (await workspace.RestoreAsync()).FailureMessages());
            Assert.Equal(["ManifestUnreadableFormat(ReasonFileInUse)"], (await workspace.VerifyAsync()).FailureMessages());
        }

        Assert.Equal(ManifestKind.Encrypted, await workspace.Operations.DetectManifestKindAsync(workspace.BackupPath, BackupWorkspace.Token));
        Assert.True((await workspace.VerifyAsync()).Completed().IsSuccess);
    }

    [Fact]
    internal async Task ManifestAnotherProgramOnlyReadsCanBeOpened()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSourceText("a.txt", "content");
        _ = (await workspace.CreateAsync()).Completed();

        await using var reader = new FileStream(workspace.ManifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        Assert.True((await workspace.VerifyAsync()).Completed().IsSuccess);
    }

    [Fact]
    internal async Task FolderWithoutAManifestIsMissing()
    {
        using var workspace = new BackupWorkspace();
        _ = Directory.CreateDirectory(workspace.BackupPath);
        await File.WriteAllTextAsync(Path.Join(workspace.BackupPath, "notes.txt"), "not a backup", BackupWorkspace.Token);

        Assert.Equal(ManifestKind.Missing, await workspace.Operations.DetectManifestKindAsync(workspace.BackupPath, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task ManifestNameTakenByAFolderIsMissing()
    {
        using var workspace = new BackupWorkspace();
        _ = Directory.CreateDirectory(workspace.ManifestPath);

        Assert.Equal(ManifestKind.Missing, await workspace.Operations.DetectManifestKindAsync(workspace.BackupPath, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task PathThatDoesNotExistIsNotFound()
    {
        using var workspace = new BackupWorkspace();

        Assert.Equal(ManifestKind.PathNotFound, await workspace.Operations.DetectManifestKindAsync(workspace.BackupPath, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task PathToAFileIsNotADirectory()
    {
        using var workspace = new BackupWorkspace();
        var file = workspace.WriteSourceText("archive.bzc", "a file, not a folder");

        Assert.Equal(ManifestKind.NotADirectory, await workspace.Operations.DetectManifestKindAsync(file, BackupWorkspace.Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative/backup")]
    [InlineData("\"\"")]
    internal async Task PathThatCannotNameAFolderIsNotFound(string path)
    {
        using var workspace = new BackupWorkspace();

        Assert.Equal(ManifestKind.PathNotFound, await workspace.Operations.DetectManifestKindAsync(path, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task QuotedPathWithSurroundingSpacesIsUnquotedBeforeItIsInspected()
    {
        using var workspace = new BackupWorkspace();
        OnDiskFormatFixtures.CopyDeployed(OnDiskFormatFixtures.All[0], workspace.BackupPath);

        Assert.Equal(
            ManifestKind.Encrypted,
            await workspace.Operations.DetectManifestKindAsync("  \"" + workspace.BackupPath + "\"  ", BackupWorkspace.Token)
        );
    }

    private static byte[] With(byte[] manifest, int offset, int value)
    {
        var copy = manifest.ToArray();
        copy[offset] = (byte)value;
        return copy;
    }

    private static byte[] WithIterations(byte[] manifest, int iterations)
    {
        var copy = manifest.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(10), iterations);
        return copy;
    }
}
