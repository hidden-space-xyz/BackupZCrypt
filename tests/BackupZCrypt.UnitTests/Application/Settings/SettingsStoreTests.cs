using System.Text.Json;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.UnitTests.Application.Settings;

/// <summary>
/// Tests for <see cref="SettingsStore"/>, which must never let a settings file stop the application.
/// </summary>
public sealed class SettingsStoreTests
{
    private readonly ISettingsService service = Substitute.For<ISettingsService>();

    private readonly SettingsStore store;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsStoreTests"/> class.
    /// </summary>
    public SettingsStoreTests()
    {
        this.store = new SettingsStore(this.service);
    }

    [Fact]
    internal async Task StoredSettingsAreLoaded()
    {
        var stored = new LanguageSettings("es");
        _ = this.service.GetOrCreateAsync<LanguageSettings>(TestContext.Current.CancellationToken).Returns(stored);

        Assert.Same(stored, await this.store.LoadAsync<LanguageSettings>(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Gets failures a settings file can cause while it is read or written.
    /// </summary>
    public static TheoryData<Exception> Failures =>
    [
        new IOException("locked"),
        new UnauthorizedAccessException("denied"),
        new JsonException("malformed"),
        new InvalidOperationException("odd"),
    ];

    [Theory]
    [MemberData(nameof(Failures))]
    internal async Task SettingsThatCannotBeLoadedFallBackToTheDefaults(Exception failure)
    {
        _ = this.service.GetOrCreateAsync<RecentPathSettings>(Arg.Any<CancellationToken>()).ThrowsAsync(failure);

        var loaded = await this.store.LoadAsync<RecentPathSettings>(TestContext.Current.CancellationToken);

        Assert.Same(RecentPathSettings.DefaultValue, loaded);
    }

    [Fact]
    internal async Task SavingReportsSuccess()
    {
        var settings = new LanguageSettings("en");

        var result = await this.store.SaveAsync(settings, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        await this.service.Received(1).SaveAsync(settings, TestContext.Current.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    internal async Task AFailedSaveIsReportedWithTheReason(Exception failure)
    {
        _ = this.service.SaveAsync(Arg.Any<LanguageSettings>(), Arg.Any<CancellationToken>()).ThrowsAsync(failure);

        var result = await this.store.SaveAsync(new LanguageSettings("en"), TestContext.Current.CancellationToken);

        MessageAssert.Equal([MessageAssert.Message(MessageCode.UnexpectedErrorFormat, failure.Message)], result.Errors);
    }

    [Fact]
    internal async Task CancellationIsNeverMistakenForAFailure()
    {
        _ = this.service.GetOrCreateAsync<LanguageSettings>(Arg.Any<CancellationToken>()).ThrowsAsync(new OperationCanceledException());
        _ = this.service.SaveAsync(Arg.Any<LanguageSettings>(), Arg.Any<CancellationToken>()).ThrowsAsync(new OperationCanceledException());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => this.store.LoadAsync<LanguageSettings>(TestContext.Current.CancellationToken)
        );
        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => this.store.SaveAsync(new LanguageSettings(), TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal void TheFilePathComesFromTheService()
    {
        _ = this.service.GetFilePath<RecentPathSettings>().Returns("/settings/recent.json");

        Assert.Equal("/settings/recent.json", this.store.GetFilePath<RecentPathSettings>());
    }
}
