using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

using BackupZCrypt.Desktop.Assets;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.UITests.Headless;
using BackupZCrypt.UITests.Hosting;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the main window over the real shell view model: the sidebar lists and switches the pages, the custom
/// title bar and window buttons drive the window, and the window cannot be closed by the user mid-operation.
/// </summary>
/// <param name="session">The headless session the window is shown in.</param>
public sealed class MainWindowTests(HeadlessSession session)
{
    /// <summary>
    /// Gets the position of every operation in the upper list with the page it opens.
    /// </summary>
    public static TheoryData<int, Type> Operations => new()
    {
        { 0, typeof(CreateBackupView) },
        { 1, typeof(UpdateBackupView) },
        { 2, typeof(RestoreBackupView) },
        { 3, typeof(VerifyBackupView) },
    };

    [Fact]
    internal async Task SidebarListsEveryPageWithItsTitleAndIconAndTheVersion()
    {
        await session.RunAsync(() =>
        {
            using var shell = new Shell();

            Assert.Equal<(string, Geometry?)>(
                [
                    (Strings.NavCreate, Icons.ShieldLock),
                    (Strings.NavUpdate, Icons.ArrowSync),
                    (Strings.NavRestore, Icons.BoxArrowDown),
                    (Strings.NavVerify, Icons.ShieldCheck),
                ],
                Entries(shell.OperationList)
            );
            Assert.Equal<(string, Geometry?)>([(Strings.NavSettings, Icons.Settings), (Strings.NavAbout, Icons.Info)], Entries(shell.UtilityList));
            Assert.Equal(shell.ViewModel.VersionText, shell.Window.ByAutomationId<TextBlock>("VersionText").Text);
            Assert.Equal(0, shell.OperationList.SelectedIndex);
            Assert.IsType<CreateBackupView>(Assert.Single(shell.ShownPages));
        });
    }

    [Theory]
    [MemberData(nameof(Operations))]
    internal async Task ClickingAnOperationShowsItsPageAlone(int position, Type pageType)
    {
        await session.RunAsync(async () =>
        {
            using var shell = new Shell();
            shell.UtilityList.Descendants<ListBoxItem>()[0].MouseClick();
            await UiWait.UntilAsync(() => shell.ShownPages is [SettingsView], "the settings page is shown");

            shell.OperationList.Descendants<ListBoxItem>()[position].MouseClick();

            await UiWait.UntilAsync(() => shell.ShownPages is [var page] && page.GetType() == pageType, "the operation's page is shown");
            Assert.Null(shell.UtilityList.SelectedItem);
            Assert.Equal(position, shell.OperationList.SelectedIndex);
        });
    }

    [Fact]
    internal async Task ClickingAPageInTheLowerListClearsTheOperationSelection()
    {
        await session.RunAsync(async () =>
        {
            using var shell = new Shell();

            shell.UtilityList.Descendants<ListBoxItem>()[1].MouseClick();

            await UiWait.UntilAsync(() => shell.ShownPages is [AboutView], "the help page is shown");
            Assert.Null(shell.OperationList.SelectedItem);
            Assert.Equal(1, shell.UtilityList.SelectedIndex);
        });
    }

    [Fact]
    internal async Task TheShownPageStaysSelectedWhenItIsClickedWithControl()
    {
        await session.RunAsync(() =>
        {
            using var shell = new Shell();

            shell.OperationList.Descendants<ListBoxItem>()[0].MouseClick(modifiers: RawInputModifiers.Control);

            Assert.Equal(0, shell.OperationList.SelectedIndex);
            Assert.IsType<CreateBackupView>(Assert.Single(shell.ShownPages));
        });
    }

    [Fact]
    internal async Task IncomingPageSettlesInPlaceAfterTheEntrance()
    {
        await session.RunAsync(async () =>
        {
            using var shell = new Shell();

            shell.OperationList.Descendants<ListBoxItem>()[3].MouseClick();
            await UiWait.UntilAsync(() => shell.ShownPages is [VerifyBackupView], "the verify page is shown");
            var presenter = shell.ShownPages[0].GetVisualParent<Visual>();
            Assert.NotNull(presenter);

            await UiWait.UntilAsync(
                () => presenter.Opacity >= 1 && presenter.RenderTransform?.Value == Matrix.Identity,
                "the verify page rests opaque and in place"
            );
        });
    }

    [Fact]
    internal async Task MaximizeButtonTogglesTheWindowAndSwapsItsGlyph()
    {
        await session.RunAsync(() =>
        {
            using var shell = new Shell();
            var maximize = shell.Window.ByAutomationId<Button>("MaximizeWindowButton");

            Assert.Equal((true, false), shell.Glyphs);

            maximize.MouseClick();
            Assert.Equal(WindowState.Maximized, shell.Window.WindowState);
            Assert.Equal((false, true), shell.Glyphs);
            Assert.Equal(shell.Window.OffScreenMargin, shell.Window.Padding);

            maximize.MouseClick();
            Assert.Equal(WindowState.Normal, shell.Window.WindowState);
            Assert.Equal((true, false), shell.Glyphs);
            Assert.Equal(default, shell.Window.Padding);
        });
    }

    [Fact]
    internal async Task MaximizeButtonIsNamedAfterWhatItDoesNext()
    {
        await session.RunAsync(() =>
        {
            using var shell = new Shell();
            var maximize = shell.Window.ByAutomationId<Button>("MaximizeWindowButton");

            Assert.Equal((Strings.WindowMaximize, Strings.WindowMaximize), (ToolTip.GetTip(maximize), AutomationProperties.GetName(maximize)));

            maximize.MouseClick();
            Assert.Equal((Strings.WindowRestore, Strings.WindowRestore), (ToolTip.GetTip(maximize), AutomationProperties.GetName(maximize)));

            maximize.MouseClick();
            Assert.Equal((Strings.WindowMaximize, Strings.WindowMaximize), (ToolTip.GetTip(maximize), AutomationProperties.GetName(maximize)));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task DoubleClickingEitherTitleBarTogglesMaximize(bool sidebarHeader)
    {
        await session.RunAsync(() =>
        {
            using var shell = new Shell();
            var titleBar = sidebarHeader ? shell.SidebarHeader : shell.TopStrip;

            titleBar.MouseDoubleClick();
            var maximized = shell.Window.WindowState;
            titleBar.MouseDoubleClick();

            Assert.Equal(WindowState.Maximized, maximized);
            Assert.Equal(WindowState.Normal, shell.Window.WindowState);
        });
    }

    [Fact]
    internal async Task SingleClicksOnTheTitleBarLeaveTheWindowState()
    {
        await session.RunAsync(() =>
        {
            using var shell = new Shell();

            shell.TopStrip.MouseClick();
            shell.TopStrip.MouseClick(MouseButton.Right);
            shell.SidebarHeader.MouseClick(MouseButton.Right);

            Assert.Equal(WindowState.Normal, shell.Window.WindowState);
        });
    }

    [Fact]
    internal async Task MinimizeButtonMinimizesTheWindow()
    {
        var state = await session.RunAsync(() =>
        {
            using var shell = new Shell();

            shell.Window.ByAutomationId<Button>("MinimizeWindowButton").MouseClick();

            return shell.Window.WindowState;
        });

        Assert.Equal(WindowState.Minimized, state);
    }

    [Fact]
    internal async Task CloseButtonClosesTheWindow()
    {
        var (closed, visible) = await session.RunAsync(() =>
        {
            using var shell = new Shell();
            var closedCount = 0;
            shell.Window.Closed += (_, _) => closedCount++;

            shell.Window.ByAutomationId<Button>("CloseWindowButton").MouseClick();

            return (closedCount, shell.Window.IsVisible);
        });

        Assert.Equal(1, closed);
        Assert.False(visible);
    }

    [Fact]
    internal async Task WindowStaysOpenWhileABackupRunsUntilTheUserCancelsIt()
    {
        await session.RunAsync(async () =>
        {
            using var shell = new Shell();
            using var files = new TemporaryDirectory();
            _ = files.WriteText(Path.Join("source", "notes.txt"), "kept safe");
            var create = shell.Window.Descendants<CreateBackupView>().Single();
            create.ByAutomationId<TextBox>("CreateSourcePath").TypeText(files.Combine("source"));
            create.ByAutomationId<TextBox>("CreateDestinationPath").TypeText(files.CreateDirectory("archive"));
            create.ByAutomationId<PasswordTextBox>("CreatePassword").TypeText(TestPasswords.Strong);
            create.ByAutomationId<PasswordTextBox>("CreateConfirmPassword").TypeText(TestPasswords.Strong);
            shell.Services.Operations.Close();
            var closeButton = shell.Window.ByAutomationId<Button>("CloseWindowButton");
            var closeButtonCenter = UserInput.CenterOf(closeButton, shell.Window);

            create.ByAutomationId<Button>("CreateStartButton").MouseClick();
            await UiWait.CompletionAsync(shell.Services.Operations.WaitUntilHeldAsync(), "the backup is running");
            var overlay = Assert.Single(OverlayLayer.GetOverlayLayer(shell.Window)!.Children.OfType<OperationDialog>());

            Assert.True(UserClose.IsRefused(shell.Window));
            shell.Window.MouseClickAt(closeButtonCenter);
            Assert.True(shell.Window.IsVisible);

            overlay.ByAutomationId<Button>("OperationCancelButton").MouseClick();
            await UiWait.UntilAsync(() => overlay.FindControl<Panel>("ResultPanel")?.IsVisible == true, "the cancellation is shown");
            Assert.Equal(Strings.ResultCancelled, overlay.ByAutomationId<TextBlock>("OperationResultTitle").Text);
            Assert.False(UserClose.IsRefused(shell.Window));
            Assert.Empty(Directory.EnumerateFileSystemEntries(files.Combine("archive")));
        });
    }

    private static List<(string Title, Geometry? Icon)> Entries(ListBox list)
    {
        return
        [
            .. list.Descendants<ListBoxItem>()
                .Select(item => (item.Descendants<TextBlock>().Single().Text ?? string.Empty, item.Descendants<PathIcon>().Single().Data)),
        ];
    }

    /// <summary>
    /// The main window shown over the real shell view model, with the parts of it the tests act on and read.
    /// </summary>
    private sealed class Shell : IDisposable
    {
        private readonly TestWindow host;

        public Shell()
        {
            this.ViewModel = this.Services.Get<MainWindowViewModel>();
            this.Window = new MainWindow { DataContext = this.ViewModel };
            this.host = TestWindow.Show(this.Window);
        }

        public DesktopServices Services { get; } = new();

        public MainWindowViewModel ViewModel { get; }

        public MainWindow Window { get; }

        public ListBox OperationList => this.Window.ByAutomationId<ListBox>("OperationNavigation");

        public ListBox UtilityList => this.Window.ByAutomationId<ListBox>("UtilityNavigation");

        public Control SidebarHeader => this.Window.Descendants<Image>().Single().GetVisualAncestors().OfType<Grid>().First();

        public Control TopStrip =>
            this.Window.Descendants<Border>()
                .Single(border => border.Parent is Grid strip && strip.Children.OfType<StackPanel>().Any(buttons => buttons.Children.OfType<Button>().Count() == 3));

        public List<UserControl> ShownPages =>
            [
                .. this.Window.Descendants<UserControl>()
                    .Where(view => view is not OperationStatusView && view.DataContext is ViewModelBase && view.IsEffectivelyShown()),
            ];

        public (bool Maximize, bool Restore) Glyphs =>
            (this.Window.FindControl<Avalonia.Controls.Shapes.Path>("MaximizeGlyph")!.IsVisible, this.Window.FindControl<Avalonia.Controls.Shapes.Path>("RestoreGlyph")!.IsVisible);

        public void Dispose()
        {
            this.host.Dispose();
            this.Services.Dispose();
        }
    }
}
