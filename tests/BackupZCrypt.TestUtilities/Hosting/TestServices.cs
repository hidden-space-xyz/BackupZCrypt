using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Composition;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;
using BackupZCrypt.Infrastructure.Settings;
using BackupZCrypt.TestUtilities.Fakes;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupZCrypt.TestUtilities.Hosting;

/// <summary>
/// Builds the application's real service graph for tests, with the three seams that would make a test
/// slow, networked, or able to touch the user's files replaced by default.
/// </summary>
public static class TestServices
{
    /// <summary>
    /// Builds a provider from the production registrations with key derivation replaced by
    /// <see cref="FastKeyDerivationStrategy"/>, the settings store replaced by an
    /// <see cref="InMemorySettingsStore"/>, and the breach checker replaced by an offline
    /// <see cref="StubPasswordBreachChecker"/>; <paramref name="configure"/> runs last and can undo any of
    /// these. The provider is validated on build, as the application's own is.
    /// </summary>
    /// <param name="configure">Further registrations, applied after the defaults above.</param>
    /// <returns>The provider; dispose it at the end of the test.</returns>
    public static ServiceProvider CreateProvider(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection().AddBackupZCryptServices();

        _ = services.UseFastKeyDerivation();
        _ = services.UseInMemorySettings(new InMemorySettingsStore());
        _ = services.UseBreachChecker(new StubPasswordBreachChecker());

        configure?.Invoke(services);

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>
    /// Replaces every key derivation strategy with a <see cref="FastKeyDerivationStrategy"/> for the same
    /// algorithm.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection UseFastKeyDerivation(this IServiceCollection services)
    {
        _ = services.RemoveAll<IKeyDerivationAlgorithmStrategy>();

        foreach (var algorithm in Enum.GetValues<KeyDerivationAlgorithm>())
        {
            _ = services.AddSingleton<IKeyDerivationAlgorithmStrategy>(new FastKeyDerivationStrategy(algorithm));
        }

        return services;
    }

    /// <summary>
    /// Restores the production Argon2id and scrypt strategies, for the few tests that must exercise the
    /// real, deliberately slow, key derivation.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection UseRealKeyDerivation(this IServiceCollection services)
    {
        _ = services.RemoveAll<IKeyDerivationAlgorithmStrategy>();
        _ = services.AddSingleton<IKeyDerivationAlgorithmStrategy, Argon2IdKeyDerivationStrategy>();
        _ = services.AddSingleton<IKeyDerivationAlgorithmStrategy, ScryptKeyDerivationStrategy>();
        return services;
    }

    /// <summary>
    /// Replaces the settings store with the given in-memory one, and removes the file-backed settings
    /// service so nothing can write under the user's application data directory.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="store">The store to register.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection UseInMemorySettings(this IServiceCollection services, InMemorySettingsStore store)
    {
        _ = services.RemoveAll<ISettingsService>();
        _ = services.RemoveAll<ISettingsStore>();
        _ = services.AddSingleton<ISettingsStore>(store);
        return services;
    }

    /// <summary>
    /// Restores the production settings store and its file-backed service, rooted in the given directory
    /// instead of the user's application data directory.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="directoryPath">The directory that holds the settings files.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection UseSettingsDirectory(this IServiceCollection services, string directoryPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(directoryPath);

        _ = services.RemoveAll<ISettingsService>();
        _ = services.RemoveAll<ISettingsStore>();
        _ = services.AddSingleton<ISettingsService>(provider =>
            new SettingsService(provider.GetRequiredService<IFileOperationsService>(), directoryPath)
        );
        _ = services.AddSingleton<ISettingsStore, SettingsStore>();
        return services;
    }

    /// <summary>
    /// Replaces the password breach checker, which would otherwise query an online service.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="checker">The checker to register.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection UseBreachChecker(this IServiceCollection services, IPasswordBreachChecker checker)
    {
        _ = services.RemoveAll<IPasswordBreachChecker>();
        _ = services.AddSingleton(checker);
        return services;
    }
}
