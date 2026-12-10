using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="BackupPreviewer"/>.
/// </summary>
public sealed class BackupPreviewerTests
{
    private static readonly DateTime Later = InMemoryFileSystem.DefaultWriteTime.AddMinutes(5);

    [Fact]
    internal async Task AnUpdatePreviewComparesTheBackupWithTheSource()
    {
        var engine = await CreatedAsync(("same.txt", new byte[10]), ("changed.txt", new byte[20]), ("z-gone.txt", new byte[30]), ("a-gone.txt", new byte[5]));
        _ = engine.AddSourceFile("changed.txt", new byte[25], Later);
        _ = engine.AddSourceFile("new.txt", new byte[7]);
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("z-gone.txt"));
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("a-gone.txt"));

        var preview = await PreviewUpdateAsync(engine);

        Assert.Equal(new BackupPreview(4, 65, 2, preview.Value.RemovedPaths, 32), preview.Value);
        Assert.Equal(["a-gone.txt", "z-gone.txt"], preview.Value.RemovedPaths);
    }

    [Fact]
    internal async Task FilesBelowAnUnreadableFolderAreNotCountedAsRemoved()
    {
        var engine = await CreatedAsync(("locked/a.txt", [1]), ("b.txt", [2]));
        engine.FileSystem.MarkInaccessible(EngineHarness.SourceFile("locked"));

        var preview = await PreviewUpdateAsync(engine);

        Assert.Equal(1, preview.Value.MatchedFiles);
        Assert.Empty(preview.Value.RemovedPaths);
        Assert.Equal(0, preview.Value.BytesToProcess);
    }

    [Fact]
    internal async Task TheBytesToProcessSaturateInsteadOfOverflowing()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        var scan = Substitute.For<IDirectoryScanService>();
        _ = scan.ScanDirectoryAsync(EngineHarness.SourcePath, Arg.Any<CancellationToken>()).Returns(
            new DirectoryScan(
                [
                    new ScannedFile(EngineHarness.SourceFile("huge-1.bin"), long.MaxValue - 10, Later),
                    new ScannedFile(EngineHarness.SourceFile("huge-2.bin"), 100, Later),
                    new ScannedFile(EngineHarness.SourceFile("odd.bin"), -50, Later),
                ],
                [],
                [],
                []
            )
        );
        var previewer = new BackupPreviewer(engine.Opener, scan);

        var preview = await previewer.PreviewUpdateAsync(
            EngineHarness.SourcePath,
            EngineHarness.BackupPath,
            EngineHarness.Password,
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(long.MaxValue, preview.Value.BytesToProcess);
    }

    [Fact]
    internal async Task AnUpdatePreviewOfABackupThatCannotBeOpenedFails()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);

        MessageAssert.Codes([MessageCode.ManifestRequiredForUpdate], (await PreviewUpdateAsync(engine)).Errors);

        _ = await engine.CreateAsync();

        MessageAssert.Codes([MessageCode.InvalidPassword], (await PreviewUpdateAsync(engine, TestPasswords.OtherStrong)).Errors);
    }

    [Fact]
    internal async Task AnUpdatePreviewOfAMissingSourceFails()
    {
        var engine = await CreatedAsync(("a.txt", [1]));
        engine.FileSystem.DeleteFile(EngineHarness.SourceFile("a.txt"));
        engine.FileSystem.DeleteEmptyDirectory(EngineHarness.SourcePath);

        MessageAssert.Codes([MessageCode.SourcePathNotExist], (await PreviewUpdateAsync(engine)).Errors);
    }

    [Fact]
    internal async Task ARestorePreviewSummarizesTheBackup()
    {
        var engine = await CreatedAsync(("a.txt", new byte[3]), ("b.txt", new byte[4]));

        var preview = await engine.Previewer.PreviewRestoreAsync(
            EngineHarness.BackupPath,
            EngineHarness.Password,
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(new BackupPreview(2, 7, 2, preview.Value.RemovedPaths, 0), preview.Value);
        Assert.Empty(preview.Value.RemovedPaths);
    }

    [Fact]
    internal async Task ARestorePreviewOfABackupThatCannotBeOpenedFails()
    {
        var engine = new EngineHarness();

        var missing = await engine.Previewer.PreviewRestoreAsync(EngineHarness.BackupPath, EngineHarness.Password, null, TestContext.Current.CancellationToken);

        MessageAssert.Codes([MessageCode.ManifestRequiredForDecryption], missing.Errors);

        _ = engine.AddSourceFile("a.txt", [1]);
        _ = await engine.CreateAsync();
        var wrong = await engine.Previewer.PreviewRestoreAsync(EngineHarness.BackupPath, TestPasswords.OtherStrong, null, TestContext.Current.CancellationToken);

        MessageAssert.Codes([MessageCode.InvalidPassword], wrong.Errors);
    }

    private static Task<Result<BackupPreview>> PreviewUpdateAsync(EngineHarness engine, string password = EngineHarness.Password)
    {
        return engine.Previewer.PreviewUpdateAsync(
            EngineHarness.SourcePath,
            EngineHarness.BackupPath,
            password,
            null,
            TestContext.Current.CancellationToken
        );
    }

    private static async Task<EngineHarness> CreatedAsync(params (string Path, byte[] Content)[] files)
    {
        var engine = new EngineHarness();

        foreach (var (path, content) in files)
        {
            _ = engine.AddSourceFile(path, content);
        }

        Assert.True((await engine.CreateAsync()).IsSuccess);
        return engine;
    }
}
