using System.Text;
using System.Text.Json;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.Infrastructure.Settings;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.TestUtilities.Hosting;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.IntegrationTests.Infrastructure.Settings;

/// <summary>
/// Loads and saves settings files in a temporary folder through the production settings store and
/// <see cref="SettingsService"/>, including files the application must refuse without overwriting.
/// </summary>
public sealed class SettingsServiceTests
{
    [Fact]
    internal async Task FirstLoadReturnsTheDefaultsAndWritesThemWithReadableEnumNames()
    {
        using var directory = new TemporaryDirectory();
        await using var services = CreateServices(directory.FullPath);
        var store = services.GetRequiredService<ISettingsStore>();

        var loaded = await store.LoadAsync<BackupCreationSettings>(BackupWorkspace.Token);
        var path = directory.Combine(BackupCreationSettings.FileName);
        var written = await File.ReadAllTextAsync(path, BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Equal(BackupCreationSettings.DefaultValue, loaded),
            () => Assert.Contains("\"KeyDerivationAlgorithm\": \"Argon2id\"", written, StringComparison.Ordinal),
            () => Assert.Contains("\"CompressionMode\": \"Automatic\"", written, StringComparison.Ordinal),
            () => Assert.Equal(path, store.GetFilePath<BackupCreationSettings>())
        );
    }

    [Fact]
    internal async Task SavedSettingsAreLoadedBackByALaterSession()
    {
        using var directory = new TemporaryDirectory();
        var creation = new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full, CheckPasswordBreach: false);
        var recent = new RecentPathSettings("C:/source \u00F1", "D:/backup");

        await using (var first = CreateServices(directory.FullPath))
        {
            var store = first.GetRequiredService<ISettingsStore>();
            Assert.True((await store.SaveAsync(creation, BackupWorkspace.Token)).IsSuccess);
            Assert.True((await store.SaveAsync(recent, BackupWorkspace.Token)).IsSuccess);
            Assert.True((await store.SaveAsync(new LanguageSettings("en"), BackupWorkspace.Token)).IsSuccess);
            Assert.True((await store.SaveAsync(new LanguageSettings("es"), BackupWorkspace.Token)).IsSuccess);
        }

        await using var second = CreateServices(directory.FullPath);
        var reloaded = second.GetRequiredService<ISettingsStore>();
        var reloadedCreation = await reloaded.LoadAsync<BackupCreationSettings>(BackupWorkspace.Token);
        var reloadedRecent = await reloaded.LoadAsync<RecentPathSettings>(BackupWorkspace.Token);
        var reloadedLanguage = await reloaded.LoadAsync<LanguageSettings>(BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Equal(creation, reloadedCreation),
            () => Assert.Equal(recent, reloadedRecent),
            () => Assert.Equal(new LanguageSettings("es"), reloadedLanguage),
            () => Assert.Equal(
                [BackupCreationSettings.FileName, LanguageSettings.FileName, RecentPathSettings.FileName],
                Directory.GetFiles(directory.FullPath).Select(static path => Path.GetFileName(path)).Order(StringComparer.Ordinal)
            )
        );
    }

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{\"EncryptionAlgorithm\": 1, \"KeyDerivationAlgorithm\": \"Scrypt\", \"CompressionMode\": \"Full\"}")]
    [InlineData("{\"EncryptionAlgorithm\": \"Rot13\", \"KeyDerivationAlgorithm\": \"Scrypt\", \"CompressionMode\": \"Full\"}")]
    internal async Task FileThatCannotBeReadAsSettingsYieldsTheDefaultsAndIsLeftAsItWas(string content)
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText(BackupCreationSettings.FileName, content);
        await using var services = CreateServices(directory.FullPath);

        var loaded = await services.GetRequiredService<ISettingsStore>().LoadAsync<BackupCreationSettings>(BackupWorkspace.Token);

        Assert.Equal(BackupCreationSettings.DefaultValue, loaded);
        Assert.Equal(content, await File.ReadAllTextAsync(path, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task FileStartingWithAByteOrderMarkIsRead()
    {
        using var directory = new TemporaryDirectory();
        var json = JsonSerializer.SerializeToUtf8Bytes(new RecentPathSettings("C:/a", "C:/b"));
        _ = directory.WriteFile(RecentPathSettings.FileName, [0xEF, 0xBB, 0xBF, .. json]);
        await using var services = CreateServices(directory.FullPath);

        var loaded = await services.GetRequiredService<ISettingsStore>().LoadAsync<RecentPathSettings>(BackupWorkspace.Token);

        Assert.Equal(new RecentPathSettings("C:/a", "C:/b"), loaded);
    }

    [Fact]
    internal async Task FileLargerThanTheLimitIsIgnoredEvenWhenValidAndIsLeftAsItWas()
    {
        using var directory = new TemporaryDirectory();
        var content = "{\"LanguageCode\": \"es\"" + new string(' ', 1024 * 1024) + "}";
        var path = directory.WriteText(LanguageSettings.FileName, content);
        await using var services = CreateServices(directory.FullPath);

        var loaded = await services.GetRequiredService<ISettingsStore>().LoadAsync<LanguageSettings>(BackupWorkspace.Token);

        Assert.Equal(LanguageSettings.DefaultValue, loaded);
        Assert.Equal(Encoding.UTF8.GetByteCount(content), new FileInfo(path).Length);
    }

    [Fact]
    internal async Task FileAnotherProgramHoldsYieldsTheDefaultsAndIsNotOverwritten()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText(LanguageSettings.FileName, "{\"LanguageCode\": \"es\"}");
        await using var services = CreateServices(directory.FullPath);
        var store = services.GetRequiredService<ISettingsStore>();

        LanguageSettings loaded;
        await using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            loaded = await store.LoadAsync<LanguageSettings>(BackupWorkspace.Token);
        }

        Assert.Equal(LanguageSettings.DefaultValue, loaded);
        Assert.Equal("{\"LanguageCode\": \"es\"}", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
        Assert.Equal(new LanguageSettings("es"), await store.LoadAsync<LanguageSettings>(BackupWorkspace.Token));
    }

    [Fact]
    internal async Task SettingsFolderThatCannotBeCreatedFailsTheSaveAndLoadsTheDefaults()
    {
        using var directory = new TemporaryDirectory();
        var blocker = directory.WriteText("settings", "a file where the folder should be");
        await using var services = CreateServices(blocker);
        var store = services.GetRequiredService<ISettingsStore>();

        var saved = await store.SaveAsync(new LanguageSettings("es"), BackupWorkspace.Token);
        var loaded = await store.LoadAsync<LanguageSettings>(BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.False(saved.IsSuccess),
            () => Assert.Equal(MessageCode.UnexpectedErrorFormat, Assert.Single(saved.Errors).Code),
            () => Assert.Equal(LanguageSettings.DefaultValue, loaded),
            () => Assert.Equal("a file where the folder should be", File.ReadAllText(blocker))
        );
    }

    [Fact]
    internal async Task CancelledSaveIsNotReportedAsAFailureAndWritesNothing()
    {
        using var directory = new TemporaryDirectory();
        var folder = directory.Combine("settings");
        await using var services = CreateServices(folder);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => services.GetRequiredService<ISettingsStore>().SaveAsync(new LanguageSettings("es"), cancellation.Token)
        );

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    internal void DefaultSettingsFolderIsInsideTheUsersLocalApplicationData()
    {
        var service = new SettingsService(new FileOperationsService());

        var path = service.GetFilePath<LanguageSettings>();

        Assert.Equal(
            Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BackupZCrypt", LanguageSettings.FileName),
            path
        );
    }

    private static ServiceProvider CreateServices(string settingsDirectory)
    {
        return TestServices.CreateProvider(services => services.UseSettingsDirectory(settingsDirectory));
    }
}
