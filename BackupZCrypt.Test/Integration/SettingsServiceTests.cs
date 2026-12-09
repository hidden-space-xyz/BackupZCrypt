using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.Infrastructure.Settings;
using BackupZCrypt.Test.Common;

using NSubstitute;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// Integration tests for loading, creating, and persisting settings through the settings service.
/// </summary>
/// <remarks>
/// Every case works against a temporary base directory, and the one case that resolves the real user
/// profile path substitutes the file service, so the fixture never reads or writes the settings of the
/// machine it runs on.
/// </remarks>
public sealed class SettingsServiceTests
{
    [Fact]
    internal async Task GetOrCreateAsync_WhenNoFile_ReturnsDefaultsAndCreatesFile()
    {
        using var dir = new TempDir();
        var service = new SettingsService(new FileOperationsService(), dir.Path);

        var filePath = service.GetFilePath<BackupCreationSettings>();
        Assert.False(File.Exists(filePath));

        var settings = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.Equal(BackupCreationSettings.DefaultValue, settings),
            () => Assert.True(File.Exists(filePath), "GetOrCreateAsync did not persist the defaults file.")
        );
    }

    [Fact]
    internal async Task GetOrCreateAsync_WhenFileCorrupted_SelfHealsToDefaults()
    {
        using var dir = new TempDir();
        var service = new SettingsService(new FileOperationsService(), dir.Path);

        var filePath = service.GetFilePath<BackupCreationSettings>();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllTextAsync(
            filePath,
            "this is not valid json {{{",
            TestContext.Current.CancellationToken
        );

        var settings = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );

        Assert.Equal(BackupCreationSettings.DefaultValue, settings);

        var reread = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );
        Assert.Equal(BackupCreationSettings.DefaultValue, reread);
    }

    [Fact]
    internal async Task GetOrCreateAsync_WhenFileExceedsSafetyLimit_ReturnsDefaultsAndKeepsTheFile()
    {
        using var dir = new TempDir();
        var service = new SettingsService(new FileOperationsService(), dir.Path);
        var filePath = service.GetFilePath<BackupCreationSettings>();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllBytesAsync(
            filePath,
            new byte[(1024 * 1024) + 1],
            TestContext.Current.CancellationToken
        );

        var settings = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.Equal(BackupCreationSettings.DefaultValue, settings),
            () => Assert.Equal((1024 * 1024) + 1, new FileInfo(filePath).Length)
        );
    }

    [Theory]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("{ \"EncryptionAlgorithm\": 7 }")]
    internal async Task GetOrCreateAsync_WhenFileHoldsNoUsableSettings_ReturnsDefaultsWithoutOverwritingIt(
        string fileContent
    )
    {
        using var dir = new TempDir();
        var service = new SettingsService(new FileOperationsService(), dir.Path);

        var filePath = service.GetFilePath<BackupCreationSettings>();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllTextAsync(filePath, fileContent, TestContext.Current.CancellationToken);

        var settings = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );

        var onDisk = await File.ReadAllTextAsync(filePath, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Equal(BackupCreationSettings.DefaultValue, settings),
            () => Assert.Equal(fileContent, onDisk)
        );
    }

    [Fact]
    internal async Task GetOrCreateAsync_FileWrittenWithAByteOrderMark_IsReadInsteadOfReset()
    {
        using var dir = new TempDir();
        var service = new SettingsService(new FileOperationsService(), dir.Path);

        var filePath = service.GetFilePath<BackupCreationSettings>();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllTextAsync(
            filePath,
            "{ \"EncryptionAlgorithm\": \"XChaCha20Poly1305\", \"KeyDerivationAlgorithm\": \"Argon2id\", \"CompressionMode\": \"Full\" }",
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            TestContext.Current.CancellationToken
        );

        var settings = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );

        Assert.Equal(
            new BackupCreationSettings(
                EncryptionAlgorithm.XChaCha20Poly1305,
                KeyDerivationAlgorithm.Argon2id,
                CompressionMode.Full
            ),
            settings
        );
    }

    [Fact]
    internal async Task GetOrCreateAsync_FileThatLeavesAChoiceOut_KeepsTheBuiltInDefaultForIt()
    {
        using var dir = new TempDir();
        var service = new SettingsService(new FileOperationsService(), dir.Path);

        var filePath = service.GetFilePath<BackupCreationSettings>();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllTextAsync(
            filePath,
            "{ \"CompressionMode\": \"Full\" }",
            TestContext.Current.CancellationToken
        );

        var settings = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );

        Assert.Equal(
            BackupCreationSettings.DefaultValue with { CompressionMode = CompressionMode.Full },
            settings
        );
    }

    [Fact]
    internal async Task GetOrCreateAsync_FileWrittenBeforeTheBreachCheckExisted_TurnsTheCheckOn()
    {
        using var dir = new TempDir();
        var service = new SettingsService(new FileOperationsService(), dir.Path);

        var filePath = service.GetFilePath<BackupCreationSettings>();
        _ = Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllTextAsync(
            filePath,
            "{ \"EncryptionAlgorithm\": \"XChaCha20Poly1305\", \"KeyDerivationAlgorithm\": \"Argon2id\", \"CompressionMode\": \"None\" }",
            TestContext.Current.CancellationToken
        );

        var settings = await service.GetOrCreateAsync<BackupCreationSettings>(
            TestContext.Current.CancellationToken
        );

        Assert.True(settings.CheckPasswordBreach);
    }

    [Fact]
    internal async Task GetOrCreateAsync_WhenBaseDirectoryMissing_CreatesTheTreeAndPersistsDefaults()
    {
        using var dir = new TempDir();
        var baseDirectory = Path.Join(dir.Path, "BackupZCrypt", "settings");
        var service = new SettingsService(new FileOperationsService(), baseDirectory);
        Assert.False(Directory.Exists(baseDirectory));

        var settings = await service.GetOrCreateAsync<LanguageSettings>(
            TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.Equal(LanguageSettings.DefaultValue, settings),
            () => Assert.True(
                File.Exists(service.GetFilePath<LanguageSettings>()),
                "A first run has to create the missing settings directory tree, not fail to save."
            )
        );
    }

    [Fact]
    internal void GetFilePath_WithNoBaseDirectoryOverride_ResolvesUnderTheUserApplicationDataFolder()
    {
        var expectedDirectory = Path.GetFullPath(
            Path.Join(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BackupZCrypt"
            )
        );

        var service = new SettingsService(Substitute.For<IFileOperationsService>());

        var filePath = service.GetFilePath<BackupCreationSettings>();

        Assert.Multiple(
            () => Assert.Equal(expectedDirectory, Path.GetDirectoryName(filePath)),
            () => Assert.Equal(BackupCreationSettings.FileName, Path.GetFileName(filePath))
        );
    }
}
