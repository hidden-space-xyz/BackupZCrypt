using Avalonia.Controls;
using Avalonia.Input;

using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Controls;

/// <summary>
/// Tests the list box that always keeps an option chosen: another option can be picked in every usual way, and no
/// input leaves none picked.
/// </summary>
/// <param name="session">The headless session the list is shown in.</param>
public sealed class ChoiceListBoxTests(HeadlessSession session)
{
    private static readonly string[] Options = ["one", "two", "three"];

    [Theory]
    [InlineData(RawInputModifiers.None)]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Shift)]
    internal async Task ClickingPicksAnotherOptionAndNeverClearsTheChosenOne(RawInputModifiers modifiers)
    {
        await session.RunAsync(() =>
        {
            var list = new ChoiceListBox { ItemsSource = Options, SelectedIndex = 1 };
            using TestWindow host = TestWindow.Show(list, 300, 300);
            List<ListBoxItem> items = list.Descendants<ListBoxItem>();

            items[1].MouseClick(modifiers: modifiers);
            Assert.Equal("two", list.SelectedItem);

            items[2].MouseClick(modifiers: modifiers);
            Assert.Equal("three", list.SelectedItem);
        });
    }

    [Fact]
    internal async Task TheKeyboardMovesTheChoiceAndNeverClearsIt()
    {
        await session.RunAsync(() =>
        {
            var list = new ChoiceListBox { ItemsSource = Options, SelectedIndex = 1 };
            using TestWindow host = TestWindow.Show(list, 300, 300);
            TopLevel topLevel = TopLevel.GetTopLevel(list)!;
            Assert.True(list.Descendants<ListBoxItem>()[1].Focus());

            topLevel.PressKey(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            Assert.Equal("two", list.SelectedItem);

            topLevel.PressKey(Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal("three", list.SelectedItem);
        });
    }
}
