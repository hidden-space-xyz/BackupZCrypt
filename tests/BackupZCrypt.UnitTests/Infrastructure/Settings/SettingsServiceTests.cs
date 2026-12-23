using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.Settings;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Infrastructure.Settings;

/// <summary>
/// Tests how settings files are read and written: defaults created for a missing file, a damaged or
/// oversized file never overwritten, enums stored by name, and the atomic write of indented JSON.
/// </summary>
public sealed class SettingsServiceTests
{
    private const int MaximumSettingsFileSize = 1024 * 1024;

    private static readonly JsonSerializerOptions EnumsByNameOnly = new()
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    private static readonly string SettingsDirectory = Path.Join(Path.GetTempPath(), "BackupZCrypt.SettingsServiceTests");

    private static readonly string BackupCreationPath = Path.Join(SettingsDirectory, "backup-creation-settings.json");

    private readonly IFileOperationsService files = Substitute.For<IFileOperationsService>();

    private readonly List<string> calls = [];

    private readonly SettingsService service;

    private byte[]? written;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsServiceTests"/> class with a file system that
    /// records what is written to it and the order of the calls made to it.
    /// </summary>
    public SettingsServiceTests()
    {
        this.service = new SettingsService(this.files, SettingsDirectory);

        _ = this.files
            .CreateDirectoryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                this.calls.Add("create " + call.Arg<string>());
                return Task.CompletedTask;
            });
        _ = this.files
            .WriteFileAtomicallyAsync(Arg.Any<string>(), Arg.Any<Func<Stream, CancellationToken, Task>>(), WriteDurability.Always, null, Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                this.calls.Add("write " + call.Arg<string>());
                using var stream = new MemoryStream();
                await call.Arg<Func<Stream, CancellationToken, Task>>()(stream, call.Arg<CancellationToken>());
                this.written = stream.ToArray();
            });
    }

    [Fact]
    internal void GetFilePath_JoinsTheSettingsDirectoryAndTheFileNameOfTheSettingsType()
    {
        Assert.Equal(BackupCreationPath, this.service.GetFilePath<BackupCreationSettings>());
        Assert.Equal(Path.Join(SettingsDirectory, "language-settings.json"), this.service.GetFilePath<LanguageSettings>());
        Assert.Equal(Path.Join(SettingsDirectory, "recent-path-settings.json"), this.service.GetFilePath<RecentPathSettings>());
    }

    [Fact]
    internal void GetFilePath_WithoutASettingsDirectory_UsesABackupZCryptFolderInTheLocalApplicationData()
    {
        var service = new SettingsService(this.files);

        Assert.Equal(
            Path.GetFullPath(
                Path.Join(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
                    "BackupZCrypt",
                    "language-settings.json"
                )
            ),
            service.GetFilePath<LanguageSettings>()
        );
    }

    [Fact]
    internal async Task GetOrCreateAsync_WhenTheFileIsMissing_WritesTheDefaultsAndReturnsThem()
    {
        var settings = await this.service.GetOrCreateAsync<BackupCreationSettings>(TestContext.Current.CancellationToken);

        Assert.Same(BackupCreationSettings.DefaultValue, settings);
        Assert.Equal(["create " + SettingsDirectory, "write " + BackupCreationPath], this.calls);
        Assert.Equal(BackupCreationSettings.DefaultValue, Deserialize<BackupCreationSettings>(this.written));
        _ = await this.files.DidNotReceive().ReadAllBytesBoundedAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal async Task GetOrCreateAsync_ReadsTheStoredSettingsWithOrWithoutAByteOrderMark(bool byteOrderMark)
    {
        var json = """
            {
              "EncryptionAlgorithm": "XChaCha20Poly1305",
              "KeyDerivationAlgorithm": "Scrypt",
              "CompressionMode": "None",
              "CheckPasswordBreach": false
            }
            """;
        this.StoreFile(BackupCreationPath, Encode(json, byteOrderMark));

        var settings = await this.service.GetOrCreateAsync<BackupCreationSettings>(TestContext.Current.CancellationToken);

        Assert.Equal(
            new BackupCreationSettings(
                EncryptionAlgorithm.XChaCha20Poly1305,
                KeyDerivationAlgorithm.Scrypt,
                CompressionMode.None,
                CheckPasswordBreach: false
            ),
            settings
        );
        Assert.Empty(this.calls);
        _ = await this.files.Received(1).ReadAllBytesBoundedAsync(
            BackupCreationPath,
            MaximumSettingsFileSize,
            TestContext.Current.CancellationToken
        );
    }

    [Fact]
    internal async Task GetOrCreateAsync_OfAFileThatLeavesSettingsOut_KeepsTheirDefaults()
    {
        this.StoreFile(BackupCreationPath, Encode("""{ "CompressionMode": "Full" }""", byteOrderMark: false));

        var settings = await this.service.GetOrCreateAsync<BackupCreationSettings>(TestContext.Current.CancellationToken);

        Assert.Equal(BackupCreationSettings.DefaultValue with { CompressionMode = CompressionMode.Full }, settings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{ "CompressionMode": "Full" """)]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{ "CompressionMode": 1 }""")]
    [InlineData("""{ "EncryptionAlgorithm": "Twofish" }""")]
    [InlineData("""{ "KeyDerivationAlgorithm": "" }""")]
    [InlineData("""{ "CheckPasswordBreach": "yes" }""")]
    internal async Task GetOrCreateAsync_OfAFileThatIsNotSettings_ReturnsTheDefaultsAndLeavesTheFileAsItWas(string content)
    {
        this.StoreFile(BackupCreationPath, Encode(content, byteOrderMark: false));

        var settings = await this.service.GetOrCreateAsync<BackupCreationSettings>(TestContext.Current.CancellationToken);

        Assert.Same(BackupCreationSettings.DefaultValue, settings);
        Assert.Empty(this.calls);
    }

    [Fact]
    internal async Task GetOrCreateAsync_OfAFileAnEditorSavedAsUtf16_ReturnsTheDefaultsAndLeavesTheFileAsItWas()
    {
        this.StoreFile(BackupCreationPath, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("""{ "CompressionMode": "Full" }""")]);

        var settings = await this.service.GetOrCreateAsync<BackupCreationSettings>(TestContext.Current.CancellationToken);

        Assert.Same(BackupCreationSettings.DefaultValue, settings);
        Assert.Empty(this.calls);
    }

    [Fact]
    internal async Task GetOrCreateAsync_OfAFileOverTheSizeLimit_ReturnsTheDefaultsAndLeavesTheFileAsItWas()
    {
        _ = this.files.FileExists(BackupCreationPath).Returns(true);
        _ = this.files
            .ReadAllBytesBoundedAsync(BackupCreationPath, MaximumSettingsFileSize, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<byte[]>(new InvalidDataException("Too large.")));

        var settings = await this.service.GetOrCreateAsync<BackupCreationSettings>(TestContext.Current.CancellationToken);

        Assert.Same(BackupCreationSettings.DefaultValue, settings);
        Assert.Empty(this.calls);
    }

    [Fact]
    internal async Task GetOrCreateAsync_WhenTheFileCannotBeRead_PropagatesTheFailure()
    {
        var failure = new IOException("Locked.");
        _ = this.files.FileExists(BackupCreationPath).Returns(true);
        _ = this.files
            .ReadAllBytesBoundedAsync(BackupCreationPath, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<byte[]>(failure));

        var exception = await Assert.ThrowsAsync<IOException>(
            () => this.service.GetOrCreateAsync<BackupCreationSettings>(TestContext.Current.CancellationToken)
        );

        Assert.Same(failure, exception);
        Assert.Empty(this.calls);
    }

    [Theory]
    [InlineData("""{ "LanguageCode": "es" }""")]
    [InlineData("{ broken")]
    internal async Task GetOrCreateAsync_WipesTheBytesItReadWhetherOrNotTheyWereSettings(string content)
    {
        var raw = Encode(content, byteOrderMark: true);
        this.StoreFile(Path.Join(SettingsDirectory, "language-settings.json"), raw);

        _ = await this.service.GetOrCreateAsync<LanguageSettings>(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(raw, static b => b != 0);
    }

    [Fact]
    internal async Task SaveAsync_WritesIndentedJsonWithEnumsByNameIntoTheSettingsDirectory()
    {
        var settings = new BackupCreationSettings(
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Scrypt,
            CompressionMode.Full,
            CheckPasswordBreach: false
        );

        await this.service.SaveAsync(settings, TestContext.Current.CancellationToken);

        Assert.Equal(["create " + SettingsDirectory, "write " + BackupCreationPath], this.calls);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "{",
                """  "EncryptionAlgorithm": "XChaCha20Poly1305",""",
                """  "KeyDerivationAlgorithm": "Scrypt",""",
                """  "CompressionMode": "Full",""",
                """  "CheckPasswordBreach": false""",
                "}"
            ),
            Encoding.UTF8.GetString(this.written!)
        );
    }

    [Fact]
    internal async Task SaveAsync_ThenGetOrCreateAsync_RestoresTheSettings()
    {
        var language = new LanguageSettings("es-ES");
        var paths = new RecentPathSettings(Path.Join("C:", "datos", "fotograf" + (char)0xED + "as"), null);

        await this.service.SaveAsync(language, TestContext.Current.CancellationToken);
        this.StoreFile(this.service.GetFilePath<LanguageSettings>(), this.written!);
        await this.service.SaveAsync(paths, TestContext.Current.CancellationToken);
        this.StoreFile(this.service.GetFilePath<RecentPathSettings>(), this.written!);

        Assert.Equal(language, await this.service.GetOrCreateAsync<LanguageSettings>(TestContext.Current.CancellationToken));
        Assert.Equal(paths, await this.service.GetOrCreateAsync<RecentPathSettings>(TestContext.Current.CancellationToken));
    }

    [Fact]
    internal async Task SaveAsync_HandsTheCallersTokenToTheFileSystem()
    {
        using var cancellation = new CancellationTokenSource();

        await this.service.SaveAsync(new LanguageSettings("en"), cancellation.Token);

        await this.files.Received(1).CreateDirectoryAsync(SettingsDirectory, cancellation.Token);
        await this.files.Received(1).WriteFileAtomicallyAsync(
            Path.Join(SettingsDirectory, "language-settings.json"),
            Arg.Any<Func<Stream, CancellationToken, Task>>(),
            WriteDurability.Always,
            null,
            cancellation.Token
        );
    }

    [Fact]
    internal async Task SaveAsync_WhenTheWriteFails_PropagatesTheFailure()
    {
        var failure = new UnauthorizedAccessException("Denied.");
        _ = this.files
            .WriteFileAtomicallyAsync(Arg.Any<string>(), Arg.Any<Func<Stream, CancellationToken, Task>>(), WriteDurability.Always, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(failure));

        var exception = await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => this.service.SaveAsync(new LanguageSettings("en"), TestContext.Current.CancellationToken)
        );

        Assert.Same(failure, exception);
    }

    [Fact]
    internal async Task SaveAsync_WithoutSettings_Throws()
    {
        var exception = await Assert.ThrowsAsync<ArgumentNullException>(
            () => this.service.SaveAsync<LanguageSettings>(null!, TestContext.Current.CancellationToken)
        );

        Assert.Equal("settings", exception.ParamName);
        Assert.Empty(this.calls);
    }

    private static byte[] Encode(string content, bool byteOrderMark)
    {
        return byteOrderMark ? [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(content)] : Encoding.UTF8.GetBytes(content);
    }

    private static T? Deserialize<T>(byte[]? json)
        where T : class, ISettings<T>
    {
        Assert.NotNull(json);
        return JsonSerializer.Deserialize<T>(json, EnumsByNameOnly);
    }

    private void StoreFile(string path, byte[] content)
    {
        _ = this.files.FileExists(path).Returns(true);
        _ = this.files.ReadAllBytesBoundedAsync(path, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(content);
    }
}
