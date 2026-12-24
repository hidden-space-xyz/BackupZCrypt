using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.UnitTests.Desktop.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="MainWindowViewModel"/>.
/// </summary>
public sealed class MainWindowViewModelTests
{
    private readonly PageHarness harness = new();

    [Fact]
    internal void ListsTheFourOperationsAboveTheApplicationPages()
    {
        var create = this.harness.CreatePage();
        var update = this.harness.UpdatePage();
        var restore = this.harness.RestorePage();
        var verify = this.harness.VerifyPage();
        var settings = this.harness.SettingsPage();
        var about = this.harness.AboutPage();

        var shell = new MainWindowViewModel(create, update, restore, verify, settings, about);

        Assert.Equal(
            [NavigationIcon.CreateBackup, NavigationIcon.UpdateBackup, NavigationIcon.RestoreBackup, NavigationIcon.VerifyBackup],
            shell.OperationItems.Select(static item => item.Icon)
        );
        Assert.Equal([Strings.NavCreate, Strings.NavUpdate, Strings.NavRestore, Strings.NavVerify], shell.OperationItems.Select(static item => item.Title));
        Assert.Equal<ViewModelBase>([create, update, restore, verify], shell.OperationItems.Select(static item => item.Page));
        Assert.Equal([NavigationIcon.Settings, NavigationIcon.About], shell.UtilityItems.Select(static item => item.Icon));
        Assert.Equal([Strings.NavSettings, Strings.NavAbout], shell.UtilityItems.Select(static item => item.Title));
        Assert.Equal<ViewModelBase>([settings, about], shell.UtilityItems.Select(static item => item.Page));
        Assert.All(shell.OperationItems.Concat(shell.UtilityItems), static item => Assert.Equal(item.Title, item.ToString()));
        Assert.Equal(about.VersionText, shell.VersionText);
    }

    [Fact]
    internal async Task OpensOnTheCreatePageAndActivatesItOnce()
    {
        var store = Substitute.For<ISettingsStore>();
        store.LoadAsync<RecentPathSettings>(Arg.Any<CancellationToken>()).Returns(new RecentPathSettings("/last/source"));
        store.LoadAsync<BackupCreationSettings>(Arg.Any<CancellationToken>())
            .Returns(new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full));
        var create = new CreateBackupViewModel(
            this.harness.Operations,
            store,
            this.harness.FilePicker,
            this.harness.Clipboard,
            this.harness.Passwords,
            this.harness.Catalog
        );
        var update = this.harness.UpdatePage();

        var shell = new MainWindowViewModel(create, update, this.harness.RestorePage(), this.harness.VerifyPage(), this.harness.SettingsPage(), this.harness.AboutPage());

        Assert.Same(shell.OperationItems[0], shell.SelectedOperation);
        Assert.Null(shell.SelectedUtility);
        Assert.Same(create, shell.CurrentPage);
        Assert.True(create.IsActivePage);
        Assert.False(update.IsActivePage);
        Assert.Equal("/last/source", create.SourcePath);
        Assert.Equal("Scrypt", create.KeyDerivationName);
        _ = await store.Received(1).LoadAsync<BackupCreationSettings>(Arg.Any<CancellationToken>());
    }

    [Fact]
    internal void ShowsAnApplicationPageAndClearsTheOperationSelection()
    {
        this.harness.Settings.Seed(new LanguageSettings("es"));
        var shell = this.CreateShell();
        var create = shell.CurrentPage;
        var settingsItem = shell.UtilityItems[0];
        var settings = (SettingsViewModel)settingsItem.Page;
        var changes = new PropertyChangedRecorder(shell);

        shell.SelectedUtility = settingsItem;

        Assert.Null(shell.SelectedOperation);
        Assert.Same(settings, shell.CurrentPage);
        Assert.True(settings.IsActivePage);
        Assert.False(create.IsActivePage);
        Assert.Equal("es", settings.SelectedLanguage.Code);
        Assert.Contains(nameof(MainWindowViewModel.CurrentPage), changes.Names);
        Assert.Contains(nameof(MainWindowViewModel.SelectedOperation), changes.Names);
    }

    [Fact]
    internal void ReturnsToAnOperationAndClearsTheApplicationPageSelection()
    {
        this.harness.Settings.Seed(new RecentPathSettings("/last/source", "/last/backup"));
        var shell = this.CreateShell();
        shell.SelectedUtility = shell.UtilityItems[1];
        var restoreItem = shell.OperationItems[2];
        var restore = (RestoreBackupViewModel)restoreItem.Page;

        shell.SelectedOperation = restoreItem;

        Assert.Null(shell.SelectedUtility);
        Assert.Same(restore, shell.CurrentPage);
        Assert.True(restore.IsActivePage);
        Assert.False(shell.UtilityItems[1].Page.IsActivePage);
        Assert.Equal("/last/backup", restore.SourcePath);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    internal void MarksOnlyTheShownPageAsActive(bool utility, int index)
    {
        var shell = this.CreateShell();
        var item = utility ? shell.UtilityItems[index] : shell.OperationItems[index];

        if (utility)
        {
            shell.SelectedUtility = item;
        }
        else
        {
            shell.SelectedOperation = item;
        }

        Assert.Same(item.Page, shell.CurrentPage);
        Assert.All(
            shell.OperationItems.Concat(shell.UtilityItems),
            other => Assert.Equal(ReferenceEquals(other, item), other.Page.IsActivePage)
        );
    }

    [Fact]
    internal void KeepsThePageShownWhileAListClearsItsSelection()
    {
        var shell = this.CreateShell();
        var create = shell.CurrentPage;

        shell.SelectedOperation = null;

        Assert.Same(create, shell.CurrentPage);
        Assert.True(create.IsActivePage);
        Assert.Null(shell.SelectedUtility);

        var settingsItem = shell.UtilityItems[0];
        shell.SelectedUtility = settingsItem;
        shell.SelectedUtility = null;

        Assert.Same(settingsItem.Page, shell.CurrentPage);
        Assert.True(settingsItem.Page.IsActivePage);
        Assert.Null(shell.SelectedOperation);
    }

    [Fact]
    internal void RejectsAMissingHelpPage()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new MainWindowViewModel(
            this.harness.CreatePage(),
            this.harness.UpdatePage(),
            this.harness.RestorePage(),
            this.harness.VerifyPage(),
            this.harness.SettingsPage(),
            null!
        ));

        Assert.Equal("about", exception.ParamName);
    }

    private MainWindowViewModel CreateShell()
    {
        return new(
            this.harness.CreatePage(),
            this.harness.UpdatePage(),
            this.harness.RestorePage(),
            this.harness.VerifyPage(),
            this.harness.SettingsPage(),
            this.harness.AboutPage()
        );
    }
}
