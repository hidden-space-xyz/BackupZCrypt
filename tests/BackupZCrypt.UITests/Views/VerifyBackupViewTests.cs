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
/// Tests the verify page over its real view model and a real archive: it needs only the backup and its password,
/// and reports an intact backup in its own words.
/// </summary>
/// <param name="session">The headless session the page is shown in.</param>
public sealed class VerifyBackupViewTests(HeadlessSession session)
{
    [Fact]
    internal async Task VerifyingNeedsOnlyTheBackupAndItsPassword()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var archive = await page.CreateArchiveAsync(page.WriteSource(), TestPasswords.Strong);
            var start = page.Find<Button>("VerifyStartButton");

            page.Find<TextBox>("VerifyBackupPath").TypeText(archive);
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the backup is detected");
            Assert.True(page.Notice("success").IsEffectivelyShown());
            Assert.False(start.IsEffectivelyEnabled);
            page.Find<PasswordTextBox>("VerifyPassword").TypeText(TestPasswords.Strong);
            Assert.True(start.IsEffectivelyEnabled);

            start.MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.StartCommand.ExecutionTask!, "the verification finishes");

            var overlay = await page.WaitForOverlayAsync();
            Assert.Equal(Strings.VerifySuccessTitle, overlay.ByAutomationId<TextBlock>("OperationResultTitle").Text);
            await page.CloseOverlayAsync();
        });
    }

    [Fact]
    internal async Task FileInsteadOfAFolderSaysWhy()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var file = page.Files.WriteText("not-a-backup.txt", "just a file");

            page.Find<TextBox>("VerifyBackupPath").TypeText(file);
            await UiWait.UntilAsync(() => page.ViewModel.HasDetection, "the path is inspected");

            Assert.True(page.Notice("warning").IsEffectivelyShown());
            Assert.Equal(Strings.DetectNotADirectory, page.NoticeText("warning"));
            Assert.False(page.Find<PasswordTextBox>("VerifyPassword").IsEffectivelyShown());
            Assert.False(page.Find<Button>("VerifyStartButton").IsEffectivelyEnabled);
        });
    }

    [Fact]
    internal async Task RevealToggleAndFolderButtonWork()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var archive = await page.CreateArchiveAsync(page.WriteSource(), TestPasswords.Strong);
            page.Services.FilePicker.Enqueue(archive);

            page.Find<Button>("VerifyPickBackupFolder").MouseClick();
            await UiWait.UntilAsync(() => page.ViewModel.IsBackupDetected, "the picked backup is detected");
            page.Find<ToggleButton>("VerifyRevealPassword").MouseClick();

            Assert.Equal(archive, page.Find<TextBox>("VerifyBackupPath").Text);
            Assert.True(page.Find<PasswordTextBox>("VerifyPassword").RevealPassword);
        });
    }

    private static Task<PageHost<VerifyBackupViewModel>> ShowAsync()
    {
        return PageHost<VerifyBackupViewModel>.ShowAsync(() => new VerifyBackupView());
    }
}
