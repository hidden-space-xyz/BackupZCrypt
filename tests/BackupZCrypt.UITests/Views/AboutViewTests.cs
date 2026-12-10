using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

using BackupZCrypt.Desktop.Models;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the help page: its sections start collapsed, and expanding one lists exactly the algorithms the page's
/// view model describes, in its order.
/// </summary>
/// <param name="session">The headless session the page is shown in.</param>
public sealed class AboutViewTests(HeadlessSession session)
{
    [Fact]
    internal async Task SectionsStartCollapsedAndExpandWhenTheirHeaderIsClicked()
    {
        var (collapsed, expanded) = await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var sections = page.Window.Descendants<Expander>();
            var initiallyExpanded = sections.Count(section => section.IsExpanded);

            HeaderOf(sections[0]).MouseClick();

            return (initiallyExpanded == 0 && sections.Count == 6, sections[0].IsExpanded);
        });

        Assert.True(collapsed);
        Assert.True(expanded);
    }

    [Fact]
    internal async Task AlgorithmSectionsListTheAlgorithmsTheViewModelDescribes()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var sections = page.Window.Descendants<Expander>();

            Assert.Equal(Describe(page.ViewModel.EncryptionAlgorithms), Expand(SectionTitled(sections, Strings.EncryptionLabel)));
            Assert.Equal(Describe(page.ViewModel.KeyDerivationAlgorithms), Expand(SectionTitled(sections, Strings.KeyDerivationLabel)));
            Assert.Equal(Describe(page.ViewModel.CompressionAlgorithms), Expand(SectionTitled(sections, Strings.CompressionLabel)));
            Assert.Equal(Strings.HkdfSha256DisplayName, page.ViewModel.KeyDerivationAlgorithms[^1].Name);
        });
    }

    private static Task<PageHost<AboutViewModel>> ShowAsync()
    {
        return PageHost<AboutViewModel>.ShowAsync(() => new AboutView(), windowHeight: 4000);
    }

    private static ToggleButton HeaderOf(Expander section)
    {
        return section.Descendants<ToggleButton>().First();
    }

    private static Expander SectionTitled(List<Expander> sections, string title)
    {
        return sections.Single(section => section.Header is TextBlock header && header.Text == title);
    }

    private static List<string> Expand(Expander section)
    {
        HeaderOf(section).MouseClick();
        Dispatcher.UIThread.RunJobs();
        Assert.True(section.IsExpanded);

        var list = section.Descendants<ItemsControl>().Single(items => items.Classes.Contains("algorithms"));
        return [.. list.Descendants<TextBlock>().Select(text => text.Text ?? string.Empty)];
    }

    private static List<string> Describe(IEnumerable<AlgorithmInfo> algorithms)
    {
        return [.. algorithms.SelectMany(algorithm => new[] { algorithm.Name, algorithm.Summary, algorithm.Description })];
    }
}
