using System.Collections.Concurrent;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;

namespace BackupZCrypt.TestUtilities.Fakes;

/// <summary>
/// A settings store held in memory: loads return what was last saved or seeded, or the type's defaults.
/// </summary>
public sealed class InMemorySettingsStore : ISettingsStore
{
    private readonly ConcurrentDictionary<Type, object> values = new();

    private int saveCount;

    /// <summary>
    /// Gets or sets the result every save returns. A failure is returned without storing anything, as a
    /// failed write would leave the previous settings in place.
    /// </summary>
    public Result SaveResult { get; set; } = Result.Success();

    /// <summary>
    /// Gets how many times <see cref="SaveAsync{TSettings}"/> has been called, failed saves included.
    /// </summary>
    public int SaveCount => Volatile.Read(ref this.saveCount);

    /// <summary>
    /// Stores settings as if they had been saved earlier, without counting a save.
    /// </summary>
    /// <typeparam name="TSettings">The settings type.</typeparam>
    /// <param name="settings">The settings to store.</param>
    public void Seed<TSettings>(TSettings settings)
        where TSettings : class, ISettings<TSettings>
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.values[typeof(TSettings)] = settings;
    }

    /// <inheritdoc />
    public Task<TSettings> LoadAsync<TSettings>(CancellationToken cancellationToken = default)
        where TSettings : class, ISettings<TSettings>
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(
            this.values.TryGetValue(typeof(TSettings), out var stored) ? (TSettings)stored : TSettings.DefaultValue
        );
    }

    /// <inheritdoc />
    public Task<Result> SaveAsync<TSettings>(TSettings settings, CancellationToken cancellationToken = default)
        where TSettings : class, ISettings<TSettings>
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();

        _ = Interlocked.Increment(ref this.saveCount);

        if (this.SaveResult.IsSuccess)
        {
            this.values[typeof(TSettings)] = settings;
        }

        return Task.FromResult(this.SaveResult);
    }

    /// <inheritdoc />
    public string GetFilePath<TSettings>()
        where TSettings : class, ISettings<TSettings>
    {
        return Path.Join(Path.GetTempPath(), "BackupZCrypt.InMemorySettings", TSettings.FileName);
    }
}
