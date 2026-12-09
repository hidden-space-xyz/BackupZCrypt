using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

using BackupZCrypt.Desktop;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Unit.Desktop.Views;

/// <summary>
/// UI tests for the page views: each page lists every option its ViewModel offers, binds its password boxes,
/// and can be walked with the keyboard, the settings page turns the password breach check on and off, and the
/// create page offers no manual breach check.
/// </summary>
public sealed class PageViewsTests
{
    [Fact]
    internal Task SettingsView_TileLists_NeverClipTheTilesTheyLayOut()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var page = services.GetRequiredService<SettingsViewModel>();
            await page.OnNavigatedToAsync();
            var window = HeadlessUi.Show(new SettingsView { DataContext = page });

            try
            {
                var lists = window.GetLogicalDescendants().OfType<ListBox>().Where(static l => l.Classes.Contains("tiles")).ToArray();
                await HeadlessUi.WaitUntilAsync(() => lists.All(static l => l.GetRealizedContainers().Count() == l.ItemCount));

                Assert.Multiple(
                    () => Assert.Equal(3, lists.Length),
                    () => Assert.All(
                        lists.SelectMany(static l => l.GetRealizedContainers().Select(item => (List: l, Item: item))),
                        static pair => Assert.DoesNotContain(
                            pair.Item.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, pair.List.GetVisualParent())),
                            static ancestor => ancestor.ClipToBounds
                        )
                    )
                );
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    internal Task SettingsView_ShowsEveryOptionTheSettingsOffer()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var page = services.GetRequiredService<SettingsViewModel>();
            await page.OnNavigatedToAsync();
            var window = HeadlessUi.Show(new SettingsView { DataContext = page });

            try
            {
                var lists = window.GetLogicalDescendants().OfType<ListBox>().ToArray();
                await HeadlessUi.WaitUntilAsync(() => lists.All(static l => l.GetRealizedContainers().Count() == l.ItemCount));

                Assert.Multiple(
                    () => Assert.Contains(lists, l => ReferenceEquals(l.ItemsSource, page.EncryptionOptions)),
                    () => Assert.Contains(lists, l => ReferenceEquals(l.ItemsSource, page.KeyDerivationOptions)),
                    () => Assert.Contains(lists, l => ReferenceEquals(l.ItemsSource, page.CompressionOptions)),
                    () => Assert.Contains(lists, l => ReferenceEquals(l.ItemsSource, page.LanguageOptions)),
                    () => Assert.Contains(lists, l => ReferenceEquals(l.ItemsSource, page.DataUnitOptions)),
                    () => Assert.All(lists, static l => Assert.NotNull(l.SelectedItem))
                );
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    internal Task AboutView_DescribesEveryAlgorithm()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var page = services.GetRequiredService<AboutViewModel>();
            var window = HeadlessUi.Show(new AboutView { DataContext = page });

            try
            {
                var names = page.EncryptionAlgorithms.Concat(page.KeyDerivationAlgorithms)
                    .Concat(page.CompressionAlgorithms)
                    .Select(static a => a.Name)
                    .ToArray();

                await HeadlessUi.WaitUntilAsync(() => names.All(TextsShownIn(window).Contains));

                Assert.All(names, name => Assert.Contains(name, TextsShownIn(window)));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    internal Task AboutView_DescribesDeduplicationWithItsChunkingAndHashing()
    {
        return HeadlessUi.RunAsync(() =>
        {
            using var services = DesktopShell.CreateServices();
            var window = HeadlessUi.Show(new AboutView { DataContext = services.GetRequiredService<AboutViewModel>() });

            try
            {
                var inHelp = TextsShownIn(window);

                Assert.Multiple(
                    () => Assert.Contains(Strings.DeduplicationSection, inHelp),
                    () => Assert.Contains(Strings.DeduplicationIntro, inHelp),
                    () => Assert.Contains(Strings.ChunkingName, inHelp),
                    () => Assert.Contains(Strings.ChunkingDescription, inHelp),
                    () => Assert.Contains(Strings.ChunkHashName, inHelp),
                    () => Assert.Contains(Strings.ChunkHashDescription, inHelp)
                );
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(typeof(CreateBackupViewModel), 2)]
    [InlineData(typeof(UpdateBackupViewModel), 1)]
    [InlineData(typeof(RestoreBackupViewModel), 1)]
    [InlineData(typeof(VerifyBackupViewModel), 1)]
    internal Task OperationPages_BindTheirPasswordBoxesAndCanBeWalkedWithTheKeyboard(Type pageType, int passwordBoxes)
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var page = (ViewModelBase)services.GetRequiredService(pageType);
            await page.OnNavigatedToAsync();
            page.IsActivePage = true;
            var view = new ViewLocator().Build(page)!;
            view.DataContext = page;
            var window = HeadlessUi.Show(view);

            try
            {
                var boxes = window.GetLogicalDescendants().OfType<PasswordTextBox>().Take(passwordBoxes).ToArray();
                foreach (var box in boxes)
                {
                    box.Text = "correct horse battery";
                }

                HashSet<IInputElement> visited = [];
                for (var i = 0; i < 20; i++)
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Dispatcher.UIThread.RunJobs();
                    if (window.FocusManager?.GetFocusedElement() is { } focused)
                    {
                        _ = visited.Add(focused);
                    }
                }

                Assert.Multiple(
                    () => Assert.Equal(passwordBoxes, boxes.Length),
                    () => Assert.NotEmpty(visited),
                    () => Assert.Equal("correct horse battery", page.GetType().GetProperty("Password")!.GetValue(page))
                );
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    internal Task SettingsView_BreachCheckBox_ShowsTheSavedSettingAndTurnsTheCheckOff()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var page = services.GetRequiredService<SettingsViewModel>();
            await page.OnNavigatedToAsync();
            var window = HeadlessUi.Show(new SettingsView { DataContext = page });

            try
            {
                var checkBox = window.GetLogicalDescendants()
                    .OfType<CheckBox>()
                    .Single(static c => AutomationProperties.GetName(c) == Strings.BreachCheckLabel);
                var checkedBefore = checkBox.IsChecked;
                var shownBefore = VisibleTextsIn(window);

                _ = checkBox.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await HeadlessUi.WaitUntilAsync(() => VisibleTextsIn(window).Contains(Strings.SettingsUnsavedChanges));

                Assert.Multiple(
                    () => Assert.True(checkedBefore),
                    () => Assert.DoesNotContain(Strings.SettingsUnsavedChanges, shownBefore),
                    () => Assert.False(checkBox.IsChecked),
                    () => Assert.False(page.CheckPasswordBreach),
                    () => Assert.True(page.HasUnsavedChanges)
                );
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    internal Task BreachCheck_IsSummarizedInSettingsAndDescribedInFullInHelp()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var settings = services.GetRequiredService<SettingsViewModel>();
            await settings.OnNavigatedToAsync();
            var settingsWindow = HeadlessUi.Show(new SettingsView { DataContext = settings });
            var helpWindow = HeadlessUi.Show(new AboutView { DataContext = services.GetRequiredService<AboutViewModel>() });

            try
            {
                var inSettings = TextsShownIn(settingsWindow);
                var inHelp = TextsShownIn(helpWindow);

                Assert.Multiple(
                    () => Assert.Contains(Strings.BreachCheckSummary, inSettings),
                    () => Assert.DoesNotContain(Strings.BreachCheckDescription, inSettings),
                    () => Assert.Contains(Strings.BreachCheckSection, inHelp),
                    () => Assert.Contains(Strings.BreachCheckDescription, inHelp)
                );
            }
            finally
            {
                settingsWindow.Close();
                helpWindow.Close();
            }
        });
    }

    [Fact]
    internal Task CreateBackupView_PasswordField_OffersRevealGenerateAndCopyOnly()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var page = services.GetRequiredService<CreateBackupViewModel>();
            await page.OnNavigatedToAsync();
            var window = HeadlessUi.Show(new CreateBackupView { DataContext = page });

            try
            {
                var actions = window.GetLogicalDescendants()
                    .OfType<PasswordTextBox>()
                    .First()
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .Select(static b => AutomationProperties.GetName(b))
                    .ToArray();

                Assert.Equal<string?>(
                    [Strings.RevealPasswordTooltip, Strings.GenerateButton, Strings.CopyPasswordTooltip],
                    actions
                );
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// Collects the text of every text block below a control that is shown, together with its ancestors.
    /// </summary>
    /// <param name="root">The control whose descendants are read.</param>
    /// <returns>The texts shown.</returns>
    private static HashSet<string?> VisibleTextsIn(ILogical root)
    {
        return [.. root.GetLogicalDescendants().OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text)];
    }

    /// <summary>
    /// Collects the text of every text block below a control.
    /// </summary>
    /// <param name="root">The control whose descendants are read.</param>
    /// <returns>The texts shown.</returns>
    private static HashSet<string?> TextsShownIn(ILogical root)
    {
        return [.. root.GetLogicalDescendants().OfType<TextBlock>().Select(static t => t.Text)];
    }
}
