using BackupZCrypt.Application.Backup;
using BackupZCrypt.Desktop;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.TestUtilities.Desktop;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.TestUtilities.Hosting;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupZCrypt.UITests.Hosting;

/// <summary>
/// The application's own service container, built by <see cref="App.ConfigureServices"/>, with every seam that
/// could touch the user's machine replaced: the fast key derivation, an in-memory settings store, an offline breach
/// checker, a recording clipboard, a scripted folder picker, and backup operations a test can hold mid-run.
/// </summary>
internal sealed class DesktopServices : IDisposable
{
    public DesktopServices(Action<IServiceCollection>? configure = null)
    {
        this.Provider = App.ConfigureServices(services =>
        {
            Configure(services, this.Store, this.BreachChecker, this.Clipboard, this.FilePicker);
            configure?.Invoke(services);
        });
    }

    public InMemorySettingsStore Store { get; } = new();

    public StubPasswordBreachChecker BreachChecker { get; } = new();

    public FakeClipboardService Clipboard { get; } = new();

    public FakeFilePickerService FilePicker { get; } = new();

    public ServiceProvider Provider { get; }

    public GatedBackupOperations Operations => this.Get<GatedBackupOperations>();

    public static void Configure(
        IServiceCollection services,
        InMemorySettingsStore store,
        StubPasswordBreachChecker breachChecker,
        FakeClipboardService clipboard,
        FakeFilePickerService filePicker
    )
    {
        _ = services.UseFastKeyDerivation();
        _ = services.UseInMemorySettings(store);
        _ = services.UseBreachChecker(breachChecker);

        _ = services.RemoveAll<IClipboardService>();
        _ = services.AddSingleton<IClipboardService>(clipboard);
        _ = services.RemoveAll<IFilePickerService>();
        _ = services.AddSingleton<IFilePickerService>(filePicker);

        _ = services.RemoveAll<IBackupOperations>();
        _ = services.AddSingleton<BackupOperations>();
        _ = services.AddSingleton(provider => new GatedBackupOperations(provider.GetRequiredService<BackupOperations>()));
        _ = services.AddSingleton<IBackupOperations>(provider => provider.GetRequiredService<GatedBackupOperations>());
    }

    public T Get<T>()
        where T : notnull
    {
        return this.Provider.GetRequiredService<T>();
    }

    public void Dispose()
    {
        this.Provider.Dispose();
    }
}
