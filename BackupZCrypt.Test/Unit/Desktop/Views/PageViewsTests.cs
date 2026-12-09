using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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

                await ToggleSectionAsync(window, Strings.EncryptionLabel);
                await ToggleSectionAsync(window, Strings.KeyDerivationLabel);
                await ToggleSectionAsync(window, Strings.CompressionLabel);
                await HeadlessUi.WaitUntilAsync(() => names.All(VisibleTextsIn(window).Contains));

                Assert.All(names, name => Assert.Contains(name, VisibleTextsIn(window)));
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
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var window = HeadlessUi.Show(new AboutView { DataContext = services.GetRequiredService<AboutViewModel>() });

            try
            {
                await ToggleSectionAsync(window, Strings.DeduplicationSection);
                await HeadlessUi.WaitUntilAsync(() => VisibleTextsIn(window).Contains(Strings.ChunkHashDescription));
                var inHelp = VisibleTextsIn(window);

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
        });
    }

    [Fact]
    internal Task AboutView_OpensWithEverySectionCollapsed()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var window = HeadlessUi.Show(new AboutView { DataContext = services.GetRequiredService<AboutViewModel>() });

            try
            {
                await HeadlessUi.WaitUntilAsync(() => VisibleTextsIn(window).Contains(Strings.BreachCheckSection));
                var sections = window.GetLogicalDescendants().OfType<Expander>().ToArray();
                var titles = sections.Select(static s => (s.Header as TextBlock)?.Text).ToArray();
                var expanded = sections.Where(static s => s.IsExpanded).Select(static s => (s.Header as TextBlock)?.Text);
                var shown = VisibleTextsIn(window);

                Assert.Multiple(
                    () => Assert.Equal(
                        [
                            Strings.HelpGuideSection,
                            Strings.EncryptionLabel,
                            Strings.KeyDerivationLabel,
                            Strings.CompressionLabel,
                            Strings.DeduplicationSection,
                            Strings.BreachCheckSection,
                        ],
                        titles
                    ),
                    () => Assert.Empty(expanded),
                    () => Assert.All(titles, title => Assert.Contains(title, shown)),
                    () => Assert.DoesNotContain(Strings.HelpCreateText, shown),
                    () => Assert.DoesNotContain(Strings.EncryptionIntro, shown),
                    () => Assert.DoesNotContain(Strings.KeyDerivationIntro, shown),
                    () => Assert.DoesNotContain(Strings.CompressionIntro, shown),
                    () => Assert.DoesNotContain(Strings.DeduplicationIntro, shown),
                    () => Assert.DoesNotContain(Strings.BreachCheckDescription, shown)
                );
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    internal Task AboutView_SectionHeader_ExpandsAndCollapsesItsSectionFromTheKeyboard()
    {
        return HeadlessUi.RunAsync(async () =>
        {
            using var services = DesktopShell.CreateServices();
            var window = HeadlessUi.Show(new AboutView { DataContext = services.GetRequiredService<AboutViewModel>() });

            try
            {
                await ToggleSectionAsync(window, Strings.EncryptionLabel);
                await HeadlessUi.WaitUntilAsync(() => VisibleTextsIn(window).Contains(Strings.EncryptionIntro));
                var shownWhenExpanded = VisibleTextsIn(window);

                await ToggleSectionAsync(window, Strings.EncryptionLabel);
                await HeadlessUi.WaitUntilAsync(() => !VisibleTextsIn(window).Contains(Strings.EncryptionIntro));
                var shownWhenCollapsed = VisibleTextsIn(window);

                Assert.Multiple(
                    () => Assert.Contains(Strings.EncryptionIntro, shownWhenExpanded),
                    () => Assert.DoesNotContain(Strings.HelpCreateText, shownWhenExpanded),
                    () => Assert.DoesNotContain(Strings.EncryptionIntro, shownWhenCollapsed),
                    () => Assert.Contains(Strings.EncryptionLabel, shownWhenCollapsed)
                );
            }
            finally
            {
                window.Close();
            }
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
                await ToggleSectionAsync(helpWindow, Strings.BreachCheckSection);
                await HeadlessUi.WaitUntilAsync(() => VisibleTextsIn(helpWindow).Contains(Strings.BreachCheckDescription));
                var inSettings = TextsShownIn(settingsWindow);
                var inHelp = VisibleTextsIn(helpWindow);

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
    internal Task AlgorithmSections_AreSummarizedInSettingsAndExplainedInFullInHelp()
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
                await ToggleSectionAsync(helpWindow, Strings.EncryptionLabel);
                await ToggleSectionAsync(helpWindow, Strings.KeyDerivationLabel);
                await ToggleSectionAsync(helpWindow, Strings.CompressionLabel);
                await HeadlessUi.WaitUntilAsync(() => VisibleTextsIn(helpWindow).Contains(Strings.CompressionIntro));
                var inSettings = TextsShownIn(settingsWindow);
                var inHelp = VisibleTextsIn(helpWindow);

                Assert.Multiple(
                    () => Assert.Contains(Strings.EncryptionSummary, inSettings),
                    () => Assert.Contains(Strings.KeyDerivationSummary, inSettings),
                    () => Assert.Contains(Strings.CompressionSummary, inSettings),
                    () => Assert.DoesNotContain(Strings.EncryptionIntro, inSettings),
                    () => Assert.DoesNotContain(Strings.KeyDerivationIntro, inSettings),
                    () => Assert.DoesNotContain(Strings.CompressionIntro, inSettings),
                    () => Assert.Contains(Strings.EncryptionIntro, inHelp),
                    () => Assert.Contains(Strings.KeyDerivationIntro, inHelp),
                    () => Assert.Contains(Strings.CompressionIntro, inHelp),
                    () => Assert.DoesNotContain(Strings.EncryptionSummary, inHelp),
                    () => Assert.DoesNotContain(Strings.KeyDerivationSummary, inHelp),
                    () => Assert.DoesNotContain(Strings.CompressionSummary, inHelp)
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
    /// Presses Enter on the header of a help section, which expands a collapsed section and collapses an
    /// expanded one, and waits for the section to change.
    /// </summary>
    /// <param name="window">The window showing the help page.</param>
    /// <param name="title">The title the section shows in its header.</param>
    /// <returns>A task that completes once the section has changed.</returns>
    private static async Task ToggleSectionAsync(Window window, string title)
    {
        var section = window.GetLogicalDescendants()
            .OfType<Expander>()
            .Single(s => s.Header is TextBlock header && header.Text == title);
        var expandedBefore = section.IsExpanded;
        await HeadlessUi.WaitUntilAsync(() => section.GetVisualDescendants().OfType<ToggleButton>().Any());

        _ = section.GetVisualDescendants().OfType<ToggleButton>().First().Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await HeadlessUi.WaitUntilAsync(() => section.IsExpanded != expandedBefore);
    }

    /// <summary>
    /// Collects the text of every text block below a control that is shown, together with its ancestors. A
    /// text block a collapsed section has never laid out is not part of the visual tree and is left out.
    /// </summary>
    /// <param name="root">The control whose descendants are read.</param>
    /// <returns>The texts shown.</returns>
    private static HashSet<string?> VisibleTextsIn(ILogical root)
    {
        return
        [
            .. root.GetLogicalDescendants()
                .OfType<TextBlock>()
                .Where(static t => t.IsEffectivelyVisible && TopLevel.GetTopLevel(t) is not null)
                .Select(static t => t.Text),
        ];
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
