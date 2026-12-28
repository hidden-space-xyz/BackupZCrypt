using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;

using BackupZCrypt.Application.Backup;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.UITests.Headless;
using BackupZCrypt.UITests.Hosting;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// One page of the application shown in a window over its real view model, resolved from the application's
/// container with the test seams, as the shell shows it: active, and after its on-navigation work. It owns a
/// temporary directory for the folders the page backs up, restores, and verifies.
/// </summary>
/// <typeparam name="TViewModel">The page's view model.</typeparam>
internal sealed class PageHost<TViewModel> : IDisposable
    where TViewModel : ViewModelBase
{
    private PageHost(DesktopServices services, TViewModel viewModel, TemporaryDirectory files)
    {
        this.Services = services;
        this.ViewModel = viewModel;
        this.Files = files;
    }

    public DesktopServices Services { get; }

    public TViewModel ViewModel { get; }

    public TemporaryDirectory Files { get; }

    public TestWindow Host { get; private set; } = null!;

    public Window Window => this.Host.Window;

    public IClipboard Clipboard => this.Window.Clipboard ?? throw new InvalidOperationException("The window has no clipboard.");

    public OperationDialog? Overlay
    {
        get
        {
            var layer = OverlayLayer.GetOverlayLayer(this.Window);
            Assert.NotNull(layer);
            return layer.Children.OfType<OperationDialog>().SingleOrDefault();
        }
    }

    public static async Task<PageHost<TViewModel>> ShowAsync(
        Func<Control> createView,
        Func<PageHost<TViewModel>, Task>? arrange = null,
        double windowHeight = 760
    )
    {
        var services = new DesktopServices();
        var page = new PageHost<TViewModel>(services, services.Get<TViewModel>(), new TemporaryDirectory());

        try
        {
            if (arrange is not null)
            {
                await arrange(page);
            }

            page.ViewModel.IsActivePage = true;
            await page.ViewModel.OnNavigatedToAsync();

            var view = createView();
            view.DataContext = page.ViewModel;
            page.Host = TestWindow.Show(view, height: windowHeight);
            PasswordTextBox.SetSecretCopier(page.Window, services.Clipboard.SetSensitiveTextAsync);
            return page;
        }
        catch
        {
            page.Dispose();
            throw;
        }
    }

    public T Find<T>(string automationId)
        where T : Control
    {
        return this.Window.ByAutomationId<T>(automationId);
    }

    public Border Notice(string kind)
    {
        return this.Window.Descendants<Border>().Single(border => border.Classes.Contains("notice") && border.Classes.Contains(kind));
    }

    public string NoticeText(string kind)
    {
        return string.Concat(this.Notice(kind).Descendants<TextBlock>().Select(text => text.Text));
    }

    public string WriteSource(string folder = "source")
    {
        _ = this.Files.WriteFile(Path.Join(folder, "notes.txt"), DeterministicData.CompressibleBytes(3_000, seed: 1));
        _ = this.Files.WriteFile(Path.Join(folder, "photos", "beach.raw"), DeterministicData.RandomBytes(20_000, seed: 2));
        _ = this.Files.WriteFile(Path.Join(folder, "empty.dat"), []);
        return this.Files.Combine(folder);
    }

    public async Task<string> CreateArchiveAsync(string source, string password, string folder = "archive")
    {
        var destination = this.Files.CreateDirectory(folder);
        var request = new CreateBackupRequest(
            source,
            destination,
            password,
            password,
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id,
            ProceedOnWarnings: true
        );

        var result = await this.Services.Get<IBackupOperations>().CreateAsync(request, null, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess && result.Value.Completion?.IsSuccess == true, "The test archive could not be created.");
        return destination;
    }

    public void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        this.Window.PressKey(key, physicalKey, modifiers);
    }

    public void CopySelectionOf(TextBox box)
    {
        Assert.True(box.Focus());
        this.Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
        this.Press(Key.C, PhysicalKey.C, RawInputModifiers.Control);
    }

    public async Task<OperationDialog> WaitForOverlayAsync()
    {
        await UiWait.UntilAsync(() => this.Overlay is not null, "the operation overlay is shown");
        return this.Overlay!;
    }

    public async Task CloseOverlayAsync()
    {
        var overlay = this.Overlay;
        Assert.NotNull(overlay);

        overlay.ByAutomationId<Button>("OperationCloseButton").MouseClick();

        await UiWait.UntilAsync(() => this.Overlay is null, "the operation overlay is removed");
    }

    public void Dispose()
    {
        this.Host?.Dispose();
        this.Services.Dispose();
        this.Files.Dispose();
    }
}
