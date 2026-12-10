using Avalonia.Controls;

using BackupZCrypt.Desktop.Platform;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Platform;

/// <summary>
/// Tests the folder picker adapter in the cases the headless platform can reproduce: no window to host the
/// dialog, and a platform whose storage provider offers no folder, which the adapter reports as a cancelled pick.
/// </summary>
/// <param name="session">The headless session whose windows host the picker.</param>
public sealed class FilePickerServiceTests(HeadlessSession session)
{
    [Fact]
    internal async Task PickWithoutAWindowToHostTheDialogYieldsNoFolder()
    {
        var picked = await session.RunAsync(() => new FilePickerService(() => null).PickFolderAsync("Select a folder"));

        Assert.Null(picked);
    }

    [Fact]
    internal async Task PickThatReturnsNoFolderYieldsNoFolder()
    {
        var picked = await session.RunAsync(async () =>
        {
            using var host = TestWindow.Show(new Border(), 200, 200);

            Assert.False(host.Window.StorageProvider.CanPickFolder);
            return await new FilePickerService(() => host.Window).PickFolderAsync("Select a folder");
        });

        Assert.Null(picked);
    }

    [Fact]
    internal async Task DefaultInstanceYieldsNoFolderWithoutADesktopMainWindow()
    {
        var picked = await session.RunAsync(() =>
        {
            Assert.Null(Avalonia.Application.Current?.ApplicationLifetime);
            return new FilePickerService().PickFolderAsync("Select a folder");
        });

        Assert.Null(picked);
    }
}
