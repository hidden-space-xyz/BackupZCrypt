using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ChunkedBackupService"/>, which binds the engine's operations to the scope of one call.
/// </summary>
public sealed class ChunkedBackupServiceTests
{
    [Fact]
    internal async Task APreviewAndTheUpdateItPrecedesDeriveTheKeysAndWalkTheSourceOnce()
    {
        var engine = await CreatedAsync();
        _ = engine.AddSourceFile("b.txt", [2]);
        var derivations = engine.Derivations;
        var scans = engine.FileSystem.CountOf(FileOperation.Scan);
        using var scope = new OperationScope();
        var scoped = engine.Service.WithScope(scope);

        var preview = await scoped.PreviewUpdateAsync(EngineHarness.SourcePath, EngineHarness.BackupPath, EngineHarness.Password, TestContext.Current.CancellationToken);
        var update = await scoped.UpdateAsync(EngineHarness.SourcePath, EngineHarness.BackupPath, EngineHarness.Password, NullProgress<BackupStatus>.Instance, TestContext.Current.CancellationToken);

        Assert.True(preview.IsSuccess);
        Assert.Equal(1, update.Value.ProcessedFiles);
        Assert.Equal(derivations + 1, engine.Derivations);
        Assert.Equal(scans + 1, engine.FileSystem.CountOf(FileOperation.Scan));
    }

    [Fact]
    internal async Task APreviewAndTheRestoreItPrecedesDeriveTheKeysOnce()
    {
        var engine = await CreatedAsync();
        var derivations = engine.Derivations;
        using var scope = new OperationScope();
        var scoped = engine.Service.WithScope(scope);

        _ = await scoped.PreviewRestoreAsync(EngineHarness.BackupPath, EngineHarness.Password, TestContext.Current.CancellationToken);
        var restore = await scoped.RestoreAsync(EngineHarness.BackupPath, EngineHarness.RestorePath, EngineHarness.Password, NullProgress<BackupStatus>.Instance, TestContext.Current.CancellationToken);

        Assert.True(restore.Value.IsSuccess);
        Assert.Equal(derivations + 1, engine.Derivations);
    }

    [Fact]
    internal async Task AnUnscopedEngineDerivesTheKeysForEveryOperation()
    {
        var engine = await CreatedAsync();
        var derivations = engine.Derivations;

        _ = await engine.Service.PreviewRestoreAsync(EngineHarness.BackupPath, EngineHarness.Password, TestContext.Current.CancellationToken);
        _ = await engine.Service.RestoreAsync(EngineHarness.BackupPath, EngineHarness.RestorePath, EngineHarness.Password, NullProgress<BackupStatus>.Instance, TestContext.Current.CancellationToken);
        var verify = await engine.Service.VerifyAsync(EngineHarness.BackupPath, EngineHarness.Password, NullProgress<BackupStatus>.Instance, TestContext.Current.CancellationToken);

        Assert.True(verify.Value.IsSuccess);
        Assert.Equal(derivations + 3, engine.Derivations);
    }

    [Fact]
    internal async Task ACreateThroughTheServiceWritesTheBackup()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);

        var result = await engine.Service.CreateAsync(
            EngineHarness.SourcePath,
            EngineHarness.BackupPath,
            EngineHarness.Password,
            EngineHarness.DefaultHeader,
            NullProgress<BackupStatus>.Instance,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Value.IsSuccess);
        Assert.Equal(["a.txt"], (await engine.ReadManifestAsync()).Files.Select(static file => file.OriginalPath));
    }

    [Fact]
    internal void AScopeIsRequired()
    {
        _ = Assert.Throws<ArgumentNullException>(() => new EngineHarness().Service.WithScope(null!));
    }

    private static async Task<EngineHarness> CreatedAsync()
    {
        var engine = new EngineHarness();
        _ = engine.AddSourceFile("a.txt", [1]);
        Assert.True((await engine.CreateAsync()).IsSuccess);
        return engine;
    }
}
