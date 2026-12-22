using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the update page over its real view model and a real archive: the backup path is inspected as it is typed,
/// the password section appears only for a backup it can open, and starting updates the archive and reports what
/// was kept and removed.
/// </summary>
/// <param name="session">The headless session the page is shown in.</param>
public sealed class UpdateBackupViewTests(HeadlessSession session)
{
    [Fact]
    internal async Task TypingTheBackupPathFindsTheBackupAndAsksForItsPassword()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var source = page.WriteSource();
            var archive = await page.CreateArchiveAsync(source, TestPasswords.Strong);
            var password = page.Find<PasswordTextBox>("UpdatePassword");
            var start = page.Find<Button>("UpdateStartButton");

            Assert.False(password.IsEffectivelyShown());
            page.Find<TextBox>("UpdateSourcePath").TypeText(source);
            page.Find<TextBox>("UpdateBackupPath").TypeText(archive);
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the backup is detected");

            Assert.True(page.Notice("success").IsEffectivelyShown());
            Assert.Equal(Strings.DetectFound, page.NoticeText("success"));
            Assert.False(page.Notice("warning").IsVisible);
            Assert.True(password.IsEffectivelyShown());
            Assert.False(start.IsEffectivelyEnabled);

            password.TypeText(TestPasswords.Strong);

            Assert.True(start.IsEffectivelyEnabled);
        });
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("empty", true)]
    internal async Task PathWithoutABackupSaysWhyAndKeepsThePasswordHidden(string folder, bool exists)
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var path = exists ? page.Files.CreateDirectory(folder) : page.Files.Combine(folder);

            page.Find<TextBox>("UpdateBackupPath").TypeText(path);
            await UiWait.UntilAsync(() => page.ViewModel.HasDetection, "the path is inspected");

            Assert.True(page.Notice("warning").IsEffectivelyShown());
            Assert.Equal(exists ? Strings.DetectMissing : Strings.DetectPathNotFound, page.NoticeText("warning"));
            Assert.False(page.Notice("success").IsVisible);
            Assert.False(page.Find<PasswordTextBox>("UpdatePassword").IsEffectivelyShown());
        });
    }

    [Fact]
    internal async Task UpdatingStoresTheNewFilesAndReportsWhatWasKept()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var source = page.WriteSource();
            var archive = await page.CreateArchiveAsync(source, TestPasswords.Strong);
            _ = page.Files.WriteText(Path.Join("source", "added.txt"), "a file added after the first backup");
            page.Find<TextBox>("UpdateSourcePath").TypeText(source);
            page.Find<TextBox>("UpdateBackupPath").TypeText(archive);
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the backup is detected");
            page.Find<PasswordTextBox>("UpdatePassword").TypeText(TestPasswords.Strong);

            page.Find<Button>("UpdateStartButton").MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.StartCommand.ExecutionTask!, "the update finishes");

            var overlay = await page.WaitForOverlayAsync();
            var shownTexts = overlay.Descendants<TextBlock>().Where(text => text.IsEffectivelyShown()).Select(text => text.Text).ToList();
            Assert.Equal(Strings.ResultSuccessTitle, overlay.ByAutomationId<TextBlock>("OperationResultTitle").Text);
            Assert.NotEmpty(page.ViewModel.Session.ResultUpdateDetails);
            Assert.Contains(page.ViewModel.Session.ResultUpdateDetails, shownTexts);
            Assert.True(string.IsNullOrEmpty(page.Find<PasswordTextBox>("UpdatePassword").Text));

            await page.CloseOverlayAsync();
        });
    }

    [Fact]
    internal async Task RevealToggleShowsTheBackupPassword()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var archive = await page.CreateArchiveAsync(page.WriteSource(), TestPasswords.Strong);
            page.Find<TextBox>("UpdateBackupPath").TypeText(archive);
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the backup is detected");
            var password = page.Find<PasswordTextBox>("UpdatePassword");
            password.TypeText("typed secret");
            var value = Assert.IsType<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(password), exactMatch: false);

            Assert.Equal(new string('●', "typed secret".Length), value.Value);
            page.Find<ToggleButton>("UpdateRevealPassword").MouseClick();

            Assert.True(password.RevealPassword);
            Assert.Equal("typed secret", value.Value);
        });
    }

    [Fact]
    internal async Task FolderButtonsFillTheSourceAndBackupPaths()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var archive = await page.CreateArchiveAsync(page.WriteSource(), TestPasswords.Strong);
            page.Services.FilePicker.Enqueue("C:\\Data\\Photos");
            page.Services.FilePicker.Enqueue(archive);

            page.Find<Button>("UpdatePickSourceFolder").MouseClick();
            page.Find<Button>("UpdatePickBackupFolder").MouseClick();
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the picked backup is detected");

            Assert.Equal("C:\\Data\\Photos", page.Find<TextBox>("UpdateSourcePath").Text);
            Assert.Equal(archive, page.Find<TextBox>("UpdateBackupPath").Text);
        });
    }

    private static Task<PageHost<UpdateBackupViewModel>> ShowAsync()
    {
        return PageHost<UpdateBackupViewModel>.ShowAsync(() => new UpdateBackupView());
    }
}
