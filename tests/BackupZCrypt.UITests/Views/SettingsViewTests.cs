using Avalonia.Controls;
using Avalonia.Input;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Models;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the settings page over its real view model and an in-memory store: it shows the stored choices, marks
/// changes as unsaved, saves what the user picked, and reports a failed save and a language that needs a restart.
/// </summary>
/// <param name="session">The headless session the page is shown in.</param>
public sealed class SettingsViewTests(HeadlessSession session)
{
    [Fact]
    internal async Task StoredSettingsAreShownAsTheSelections()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync(store =>
            {
                store.Seed(new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.None, CheckPasswordBreach: false));
                store.Seed(new LanguageSettings("es"));
            });

            Assert.Equal(EncryptionAlgorithm.XChaCha20Poly1305, Selected<EncryptionOption>(page, "SettingsEncryption").Id);
            Assert.Equal(KeyDerivationAlgorithm.Scrypt, Selected<KeyDerivationOption>(page, "SettingsKeyDerivation").Id);
            Assert.Equal(CompressionMode.None, Selected<CompressionOption>(page, "SettingsCompression").Id);
            Assert.Equal("es", Selected<LanguageOption>(page, "SettingsLanguage").Code);
            Assert.False(page.Find<CheckBox>("SettingsBreachCheck").IsChecked);
            Assert.Equal(
                page.Services.Store.GetFilePath<BackupCreationSettings>(),
                page.Window.Descendants<SelectableTextBlock>().Single().Text
            );
            Assert.Equal((false, false, false), ActionBarNotes(page));
        });
    }

    [Fact]
    internal async Task ChoicesMadeOnThePageAreMarkedUnsavedUntilSaved()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync(store =>
                store.Seed(new BackupCreationSettings(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.Automatic))
            );

            ItemOf(page, "SettingsEncryption", EncryptionAlgorithm.XChaCha20Poly1305).MouseClick();
            ItemOf(page, "SettingsKeyDerivation", KeyDerivationAlgorithm.Scrypt).MouseClick();
            ItemOf(page, "SettingsCompression", CompressionMode.Full).MouseClick();
            page.Find<CheckBox>("SettingsBreachCheck").MouseClick();
            Assert.Equal((false, false, true), ActionBarNotes(page));

            page.Find<Button>("SettingsSaveButton").MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.SaveCommand.ExecutionTask!, "the settings are saved");

            Assert.Equal(
                new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full, CheckPasswordBreach: false),
                await page.Services.Store.LoadAsync<BackupCreationSettings>(TestContext.Current.CancellationToken)
            );
            Assert.Equal((true, false, false), ActionBarNotes(page));
            Assert.False(RestartNote(page).IsVisible);
        });
    }

    [Theory]
    [InlineData("SettingsEncryption", false)]
    [InlineData("SettingsEncryption", true)]
    [InlineData("SettingsKeyDerivation", false)]
    [InlineData("SettingsKeyDerivation", true)]
    [InlineData("SettingsCompression", false)]
    [InlineData("SettingsCompression", true)]
    [InlineData("SettingsLanguage", false)]
    [InlineData("SettingsLanguage", true)]
    internal async Task TheChosenOptionCannotBeClearedWithControl(string automationId, bool keyboard)
    {
        await session.RunAsync(async () =>
        {
            var stored = new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.None);
            using PageHost<SettingsViewModel> page = await ShowAsync(store =>
            {
                store.Seed(stored);
                store.Seed(new LanguageSettings("es"));
            });
            ListBoxItem chosen = page.Find<ListBox>(automationId).Descendants<ListBoxItem>().Single(static item => item.IsSelected);
            object? option = chosen.DataContext;

            if (keyboard)
            {
                Assert.True(chosen.Focus());
                page.Window.PressKey(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            }
            else
            {
                chosen.MouseClick(modifiers: RawInputModifiers.Control);
            }

            Assert.Same(option, page.Find<ListBox>(automationId).SelectedItem);
            Assert.True(chosen.IsSelected);
            Assert.Equal((false, false, false), ActionBarNotes(page));

            page.Find<Button>("SettingsSaveButton").MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.SaveCommand.ExecutionTask!, "the settings are saved");

            Assert.Equal(stored, await page.Services.Store.LoadAsync<BackupCreationSettings>(TestContext.Current.CancellationToken));
            Assert.Equal((true, false, false), ActionBarNotes(page));
        });
    }

    [Fact]
    internal async Task FailedSaveIsReportedInsteadOfTheUnsavedNote()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync(_ => { });
            page.Services.Store.SaveResult = Result.Failure(MessageCode.UnexpectedErrorFormat, "disk full");

            ItemOf(page, "SettingsCompression", CompressionMode.None).MouseClick();
            page.Find<Button>("SettingsSaveButton").MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.SaveCommand.ExecutionTask!, "the save fails");

            Assert.Equal((false, true, false), ActionBarNotes(page));
            Assert.True(page.ViewModel.HasUnsavedChanges);
        });
    }

    [Fact]
    internal async Task SavingAnotherLanguageAsksForARestart()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync(_ => { });
            var spanish = page.Find<ListBox>("SettingsLanguage")
                .Descendants<ListBoxItem>()
                .Single(item => item.DataContext is LanguageOption { Code: "es" });

            spanish.MouseClick();
            Assert.False(RestartNote(page).IsVisible);
            page.Find<Button>("SettingsSaveButton").MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.SaveCommand.ExecutionTask!, "the settings are saved");

            Assert.True(RestartNote(page).IsEffectivelyShown());
            Assert.Equal(
                "es",
                (await page.Services.Store.LoadAsync<LanguageSettings>(TestContext.Current.CancellationToken)).LanguageCode
            );
        });
    }

    private static Task<PageHost<SettingsViewModel>> ShowAsync(Action<InMemorySettingsStore> seed)
    {
        return PageHost<SettingsViewModel>.ShowAsync(
            () => new SettingsView(),
            page =>
            {
                seed(page.Services.Store);
                return Task.CompletedTask;
            },
            windowHeight: 2000
        );
    }

    private static T Selected<T>(PageHost<SettingsViewModel> page, string automationId)
    {
        var list = page.Find<ListBox>(automationId);
        var selected = Assert.Single(list.Descendants<ListBoxItem>(), item => item.IsSelected);
        Assert.Same(list.SelectedItem, selected.DataContext);
        return Assert.IsType<T>(selected.DataContext);
    }

    private static ListBoxItem ItemOf<TId>(PageHost<SettingsViewModel> page, string automationId, TId id)
        where TId : struct, Enum
    {
        return page.Find<ListBox>(automationId)
            .Descendants<ListBoxItem>()
            .Single(item =>
                item.DataContext switch
                {
                    EncryptionOption option => option.Id.Equals(id),
                    KeyDerivationOption option => option.Id.Equals(id),
                    CompressionOption option => option.Id.Equals(id),
                    _ => false,
                }
            );
    }

    private static (bool Saved, bool Failed, bool Unsaved) ActionBarNotes(PageHost<SettingsViewModel> page)
    {
        return (Note(page, Strings.SettingsSavedNotice), Note(page, Strings.SettingsSaveFailed), Note(page, Strings.SettingsUnsavedChanges));
    }

    private static bool Note(PageHost<SettingsViewModel> page, string text)
    {
        return page.Window.Descendants<TextBlock>().Single(block => block.Text == text).IsEffectivelyShown();
    }

    private static Border RestartNote(PageHost<SettingsViewModel> page)
    {
        return page.Window.Descendants<Border>()
            .Single(border => border.Classes.Contains("notice") && border.Descendants<TextBlock>().Any(text => text.Text == Strings.LanguageRestartNote));
    }
}
