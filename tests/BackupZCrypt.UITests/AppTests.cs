using System.Globalization;

using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Desktop.Platform;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Desktop;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.UITests.Headless;
using BackupZCrypt.UITests.Hosting;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupZCrypt.UITests;

/// <summary>
/// Tests the application root: the service container it builds, and the start-up it performs under the
/// desktop lifetime, applying the stored language before it builds the main window.
/// </summary>
/// <param name="session">The headless session that hosts the application.</param>
public sealed class AppTests(HeadlessSession session)
{
    [Fact]
    internal void ConfigureServicesWithoutOverridesWiresThePlatformAdapters()
    {
        using var provider = App.ConfigureServices();

        Assert.IsType<ClipboardService>(provider.GetRequiredService<IClipboardService>());
        Assert.IsType<FilePickerService>(provider.GetRequiredService<IFilePickerService>());
    }

    [Fact]
    internal async Task ConfigureServicesBuildsTheShellOverTheSingletonPages()
    {
        await session.RunAsync(() =>
        {
            using var services = new DesktopServices();

            var shell = services.Get<MainWindowViewModel>();

            Assert.Same(shell, services.Get<MainWindowViewModel>());
            Assert.Equal<ViewModelBase>(
                [
                    services.Get<CreateBackupViewModel>(),
                    services.Get<UpdateBackupViewModel>(),
                    services.Get<RestoreBackupViewModel>(),
                    services.Get<VerifyBackupViewModel>(),
                ],
                [.. shell.OperationItems.Select(item => item.Page)]
            );
            Assert.Equal<ViewModelBase>(
                [services.Get<SettingsViewModel>(), services.Get<AboutViewModel>()],
                [.. shell.UtilityItems.Select(item => item.Page)]
            );
            Assert.Same(services.Clipboard, services.Get<IClipboardService>());
            Assert.Same(services.FilePicker, services.Get<IFilePickerService>());
        });
    }

    [Fact]
    internal async Task StartupUnderTheDesktopLifetimeCreatesTheMainWindowWithTheOverriddenServices()
    {
        await session.RunAsync(() =>
        {
            using var startup = new Startup();

            startup.Run();

            var window = Assert.IsType<MainWindow>(startup.Lifetime.MainWindow);
            var shell = Assert.IsType<MainWindowViewModel>(window.DataContext);
            var settings = Assert.IsType<SettingsViewModel>(shell.UtilityItems[0].Page);

            Assert.Equal(startup.Store.GetFilePath<BackupCreationSettings>(), settings.SettingsFilePath);
            Assert.IsType<CreateBackupViewModel>(shell.CurrentPage);
            Assert.False(window.IsVisible);
        });
    }

    [Fact]
    internal async Task StartupMakesThePasswordBoxesOfTheMainWindowCopyAsASecret()
    {
        await session.RunAsync(() =>
        {
            using var startup = new Startup();
            startup.Run();
            using var host = TestWindow.Show(Assert.IsType<MainWindow>(startup.Lifetime.MainWindow));
            var password = host.Window.ByAutomationId<PasswordTextBox>("CreatePassword");
            password.TypeText(TestPasswords.Strong);
            host.Window.ByAutomationId<ToggleButton>("CreateRevealPassword").MouseClick();

            password.SelectAll();
            password.Copy();

            Assert.Equal([TestPasswords.Strong], startup.Clipboard.Writes);
        });
    }

    [Theory]
    [InlineData("es", true)]
    [InlineData("en", false)]
    internal async Task StartupAppliesTheStoredLanguageBeforeBuildingTheWindow(string languageCode, bool translated)
    {
        await session.RunAsync(() =>
        {
            using var startup = new Startup();
            var neutralTitle = Strings.NavCreate;
            startup.Store.Seed(new LanguageSettings(languageCode));

            startup.Run();

            var shell = Assert.IsType<MainWindowViewModel>(startup.Lifetime.MainWindow!.DataContext);

            Assert.Equal(languageCode, CultureInfo.CurrentUICulture.Name);
            Assert.Equal(languageCode, CultureInfo.DefaultThreadCurrentUICulture?.Name);
            Assert.Equal(Strings.NavCreate, shell.OperationItems[0].Title);
            Assert.Equal(translated, !string.Equals(neutralTitle, shell.OperationItems[0].Title, StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("es", "Cortar", "Copiar", "Pegar")]
    [InlineData("en", "Cut", "Copy", "Paste")]
    internal async Task StartupTranslatesTheMenuOfTheTextBoxes(string languageCode, params string[] entries)
    {
        await session.RunAsync(() =>
        {
            using var texts = ThemeTexts.AfterStartupIn(languageCode);

            Assert.Equal(entries, MenuEntriesOf(new TextBox { Text = "text" }));
        });
    }

    [Theory]
    [InlineData(
        "es",
        "Desplazar aquí",
        "Ir al principio",
        "Ir al final",
        "Página anterior",
        "Página siguiente",
        "Desplazar hacia arriba",
        "Desplazar hacia abajo"
    )]
    [InlineData("en", "Scroll here", "Top", "Bottom", "Page up", "Page down", "Scroll up", "Scroll down")]
    internal async Task StartupTranslatesTheMenuOfTheScrollBars(string languageCode, params string[] entries)
    {
        await session.RunAsync(() =>
        {
            using var texts = ThemeTexts.AfterStartupIn(languageCode);

            Assert.Equal(entries, MenuEntriesOf(new ScrollBar { Orientation = Orientation.Vertical, Maximum = 10, Height = 150 }));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a culture!")]
    internal async Task StartupKeepsTheSystemLanguageWhenNoUsableLanguageIsStored(string? languageCode)
    {
        await session.RunAsync(() =>
        {
            using var startup = new Startup();
            startup.Store.Seed(new LanguageSettings(languageCode));

            startup.Run();

            Assert.IsType<MainWindow>(startup.Lifetime.MainWindow);
            Assert.Equal(CultureInfo.InvariantCulture, CultureInfo.CurrentUICulture);
            Assert.Equal(CultureInfo.InvariantCulture, CultureInfo.DefaultThreadCurrentUICulture);
        });
    }

    [Fact]
    internal async Task StartupKeepsTheSystemLanguageWhenTheLanguageCannotBeRead()
    {
        await session.RunAsync(() =>
        {
            using var startup = new Startup(services =>
            {
                _ = services.RemoveAll<ISettingsStore>();
                _ = services.AddSingleton<ISettingsStore>(new UnreadableLanguageStore());
            });

            startup.Run();

            Assert.IsType<MainWindow>(startup.Lifetime.MainWindow);
            Assert.Equal(CultureInfo.InvariantCulture, CultureInfo.CurrentUICulture);
            Assert.Equal(CultureInfo.InvariantCulture, CultureInfo.DefaultThreadCurrentUICulture);
        });
    }

    [Fact]
    internal async Task StartupWithoutADesktopLifetimeBuildsNothing()
    {
        var built = await session.RunAsync(() =>
        {
            var overridesRan = false;
            var app = new App { ServiceOverrides = _ => overridesRan = true };

            app.OnFrameworkInitializationCompleted();

            return overridesRan;
        });

        Assert.False(built);
    }

    private static List<object?> MenuEntriesOf(Control control)
    {
        using var host = TestWindow.Show(control, 400, 200);

        control.MouseClick(MouseButton.Right);

        var menu = Assert.IsType<MenuFlyout>(control.ContextFlyout, exactMatch: false);
        Assert.True(menu.IsOpen);
        return [.. menu.Items.OfType<MenuItem>().Select(static item => item.Header)];
    }

    /// <summary>
    /// The texts a start-up in a language gives the theme, held by the application the headless session runs until
    /// it is disposed, so the controls of a test window show them.
    /// </summary>
    private sealed class ThemeTexts : IDisposable
    {
        private readonly IResourceDictionary resources = Avalonia.Application.Current!.Resources;

        private readonly List<object> added = [];

        private ThemeTexts(IResourceDictionary started)
        {
            foreach ((var key, var text) in started.Where(static entry => entry is { Key: string, Value: string }))
            {
                this.resources.Add(key, text);
                this.added.Add(key);
            }
        }

        public static ThemeTexts AfterStartupIn(string languageCode)
        {
            using var startup = new Startup();
            startup.Store.Seed(new LanguageSettings(languageCode));
            startup.Run();
            return new ThemeTexts(startup.Resources);
        }

        public void Dispose()
        {
            this.added.ForEach(key => this.resources.Remove(key));
        }
    }

    /// <summary>
    /// An application under a desktop lifetime of its own, with the test seams in place, started when the test asks
    /// for it. Disposing it closes the main window and restores the languages the start-up changed.
    /// </summary>
    private sealed class Startup : IDisposable
    {
        private readonly App app;

        private readonly CultureInfo uiCulture = CultureInfo.CurrentUICulture;

        private readonly CultureInfo? defaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;

        public Startup(Action<IServiceCollection>? configure = null)
        {
            this.app = new App
            {
                ApplicationLifetime = this.Lifetime,
                ServiceOverrides = services =>
                {
                    DesktopServices.Configure(services, this.Store, new(), this.Clipboard, new());
                    configure?.Invoke(services);
                },
            };
        }

        public InMemorySettingsStore Store { get; } = new();

        public FakeClipboardService Clipboard { get; } = new();

        public IResourceDictionary Resources => this.app.Resources;

        public ClassicDesktopStyleApplicationLifetime Lifetime { get; } = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        public void Run()
        {
            this.app.OnFrameworkInitializationCompleted();
        }

        public void Dispose()
        {
            this.Lifetime.MainWindow?.Close();
            this.Lifetime.Dispose();

            CultureInfo.CurrentUICulture = this.uiCulture;
            CultureInfo.DefaultThreadCurrentUICulture = this.defaultUiCulture;
        }
    }

    /// <summary>
    /// A settings store that fails to load the language settings and holds all the others in memory.
    /// </summary>
    private sealed class UnreadableLanguageStore : ISettingsStore
    {
        private readonly InMemorySettingsStore inner = new();

        public Task<TSettings> LoadAsync<TSettings>(CancellationToken cancellationToken = default)
            where TSettings : class, ISettings<TSettings>
        {
            return typeof(TSettings) == typeof(LanguageSettings)
                ? throw new IOException("The language settings cannot be read.")
                : this.inner.LoadAsync<TSettings>(cancellationToken);
        }

        public Task<Result> SaveAsync<TSettings>(TSettings settings, CancellationToken cancellationToken = default)
            where TSettings : class, ISettings<TSettings>
        {
            return this.inner.SaveAsync(settings, cancellationToken);
        }

        public string GetFilePath<TSettings>()
            where TSettings : class, ISettings<TSettings>
        {
            return this.inner.GetFilePath<TSettings>();
        }
    }
}
