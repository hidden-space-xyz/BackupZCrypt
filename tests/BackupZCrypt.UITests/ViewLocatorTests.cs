using Avalonia.Controls;

using BackupZCrypt.Desktop;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.UITests.Headless;
using BackupZCrypt.UITests.Hosting;

namespace BackupZCrypt.UITests;

/// <summary>
/// Tests the view locator the application's data templates use to draw each page view model.
/// </summary>
/// <param name="session">The headless session the views are created in.</param>
public sealed class ViewLocatorTests(HeadlessSession session)
{
    /// <summary>
    /// Gets every page view model with the view that draws it.
    /// </summary>
    public static TheoryData<Type, Type> Pages => new()
    {
        { typeof(CreateBackupViewModel), typeof(CreateBackupView) },
        { typeof(UpdateBackupViewModel), typeof(UpdateBackupView) },
        { typeof(RestoreBackupViewModel), typeof(RestoreBackupView) },
        { typeof(VerifyBackupViewModel), typeof(VerifyBackupView) },
        { typeof(SettingsViewModel), typeof(SettingsView) },
        { typeof(AboutViewModel), typeof(AboutView) },
    };

    [Theory]
    [MemberData(nameof(Pages))]
    internal async Task BuildCreatesTheViewNamedAfterThePageViewModel(Type viewModelType, Type viewType)
    {
        var built = await session.RunAsync(() =>
        {
            using var services = new DesktopServices();
            var viewModel = services.Provider.GetService(viewModelType);
            var locator = new ViewLocator();

            Assert.True(locator.Match(viewModel));
            return locator.Build(viewModel)?.GetType();
        });

        Assert.Equal(viewType, built);
    }

    [Fact]
    internal async Task BuildNamesTheMissingViewOfAViewModelWithoutOne()
    {
        var text = await session.RunAsync(() =>
        {
            var built = new ViewLocator().Build(new OrphanViewModel());
            return Assert.IsType<TextBlock>(built).Text;
        });

        Assert.Equal("Not Found: BackupZCrypt.UITests.ViewLocatorTests+OrphanView", text);
    }

    [Fact]
    internal async Task BuildDrawsNothingForNoData()
    {
        var built = await session.RunAsync(() => new ViewLocator().Build(null));

        Assert.Null(built);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a string")]
    [InlineData(42)]
    internal void MatchAcceptsOnlyViewModels(object? data)
    {
        Assert.False(new ViewLocator().Match(data));
    }

    /// <summary>
    /// A view model that has no view.
    /// </summary>
    private sealed class OrphanViewModel : ViewModelBase;
}
