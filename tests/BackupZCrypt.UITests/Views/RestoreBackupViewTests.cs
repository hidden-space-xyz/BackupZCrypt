using Avalonia.Controls;
using Avalonia.Controls.Primitives;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the restore page over its real view model and a real archive: a detected backup is restored into the
/// destination, and a wrong password is reported without losing what the user typed.
/// </summary>
/// <param name="session">The headless session the page is shown in.</param>
public sealed class RestoreBackupViewTests(HeadlessSession session)
{
    [Fact]
    internal async Task RestoringRecoversEveryFileIntoTheDestination()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var source = page.WriteSource();
            var archive = await page.CreateArchiveAsync(source, TestPasswords.Strong);
            var destination = page.Files.Combine("restored");
            var start = page.Find<Button>("RestoreStartButton");

            page.Find<TextBox>("RestoreBackupPath").TypeText(archive);
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the backup is detected");
            page.Find<TextBox>("RestoreDestinationPath").TypeText(destination);
            Assert.False(start.IsEffectivelyEnabled);
            page.Find<PasswordTextBox>("RestorePassword").TypeText(TestPasswords.Strong);

            start.MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.StartCommand.ExecutionTask!, "the restore finishes");

            var overlay = await page.WaitForOverlayAsync();
            Assert.Equal(Strings.ResultSuccessTitle, overlay.ByAutomationId<TextBlock>("OperationResultTitle").Text);
            DirectorySnapshot.AssertEquivalent(DirectorySnapshot.Capture(source), DirectorySnapshot.Capture(destination));
            Assert.True(string.IsNullOrEmpty(page.Find<PasswordTextBox>("RestorePassword").Text));

            await page.CloseOverlayAsync();
        });
    }

    [Fact]
    internal async Task WrongPasswordIsReportedAndKeptForAnotherTry()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var archive = await page.CreateArchiveAsync(page.WriteSource(), TestPasswords.Strong);
            var destination = page.Files.Combine("restored");
            page.Find<TextBox>("RestoreBackupPath").TypeText(archive);
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the backup is detected");
            page.Find<TextBox>("RestoreDestinationPath").TypeText(destination);
            page.Find<PasswordTextBox>("RestorePassword").TypeText(TestPasswords.OtherStrong);

            page.Find<Button>("RestoreStartButton").MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.StartCommand.ExecutionTask!, "the restore is refused");

            var overlay = await page.WaitForOverlayAsync();
            var errors = overlay.ByAutomationId<ItemsControl>("OperationErrors").Descendants<TextBlock>().Select(text => text.Text);
            Assert.Equal(Strings.ResultErrorTitle, overlay.ByAutomationId<TextBlock>("OperationResultTitle").Text);
            Assert.Contains(MessageLocalizer.Localize(new LocalizableMessage(MessageCode.InvalidPassword)), errors);
            Assert.Equal(TestPasswords.OtherStrong, page.Find<PasswordTextBox>("RestorePassword").Text);
            Assert.False(Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any());

            await page.CloseOverlayAsync();
            Assert.True(page.Find<Button>("RestoreStartButton").IsEffectivelyEnabled);
        });
    }

    [Fact]
    internal async Task RevealToggleShowsTheBackupPassword()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var archive = await page.CreateArchiveAsync(page.WriteSource(), TestPasswords.Strong);
            page.Find<TextBox>("RestoreBackupPath").TypeText(archive);
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the backup is detected");
            var reveal = page.Find<ToggleButton>("RestoreRevealPassword");
            var password = page.Find<PasswordTextBox>("RestorePassword");

            reveal.MouseClick();
            Assert.True(password.RevealPassword);
            reveal.MouseClick();
            Assert.False(password.RevealPassword);
        });
    }

    [Fact]
    internal async Task FolderButtonsFillTheBackupAndDestinationPaths()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            page.Services.FilePicker.Enqueue("E:\\Backups\\Photos");
            page.Services.FilePicker.Enqueue("C:\\Restored");

            page.Find<Button>("RestorePickBackupFolder").MouseClick();
            page.Find<Button>("RestorePickDestinationFolder").MouseClick();

            Assert.Equal("E:\\Backups\\Photos", page.Find<TextBox>("RestoreBackupPath").Text);
            Assert.Equal("C:\\Restored", page.Find<TextBox>("RestoreDestinationPath").Text);
        });
    }

    private static Task<PageHost<RestoreBackupViewModel>> ShowAsync()
    {
        return PageHost<RestoreBackupViewModel>.ShowAsync(() => new RestoreBackupView());
    }
}
