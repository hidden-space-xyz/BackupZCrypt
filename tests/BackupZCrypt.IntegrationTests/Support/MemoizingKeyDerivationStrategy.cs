using System.Collections.Concurrent;
using System.Globalization;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// The production key derivation function behind a cache shared by every test of the assembly: each
/// distinct password, salt, and cost is derived once by the real, deliberately slow, function, and
/// every later request for the same inputs receives the same key. At most two real derivations run at
/// once, so the memory-hard functions never compete for more memory than a test machine can spare.
/// </summary>
/// <param name="inner">The production strategy that derives a key the first time it is asked.</param>
internal sealed class MemoizingKeyDerivationStrategy(IKeyDerivationAlgorithmStrategy inner) : IKeyDerivationAlgorithmStrategy
{
    private static readonly ConcurrentDictionary<string, Lazy<byte[]>> Keys = new(StringComparer.Ordinal);

    private static readonly SemaphoreSlim RealDerivations = new(2, 2);

    public KeyDerivationAlgorithm Id => inner.Id;

    public void DeriveKey(string password, byte[] salt, KeyDerivationParameters parameters, Span<byte> key)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);

        var length = key.Length;
        var cacheKey = string.Join(
            '\n',
            this.Id.ToString(),
            password,
            Convert.ToHexString(salt),
            parameters.MemorySize.ToString(CultureInfo.InvariantCulture),
            parameters.Iterations.ToString(CultureInfo.InvariantCulture),
            length.ToString(CultureInfo.InvariantCulture)
        );

        var derived = Keys.GetOrAdd(
            cacheKey,
            _ => new Lazy<byte[]>(() => this.DeriveOnce(password, salt, parameters, length), LazyThreadSafetyMode.ExecutionAndPublication)
        );

        derived.Value.CopyTo(key);
    }

    private byte[] DeriveOnce(string password, byte[] salt, KeyDerivationParameters parameters, int length)
    {
        var key = new byte[length];

        RealDerivations.Wait(TestContext.Current.CancellationToken);

        try
        {
            inner.DeriveKey(password, salt, parameters, key);
        }
        finally
        {
            _ = RealDerivations.Release();
        }

        return key;
    }
}

/// <summary>
/// Registers the production key derivation functions behind <see cref="MemoizingKeyDerivationStrategy"/>.
/// </summary>
internal static class MemoizedKeyDerivation
{
    internal static IServiceCollection UseMemoizedRealKeyDerivation(this IServiceCollection services)
    {
        _ = services.RemoveAll<IKeyDerivationAlgorithmStrategy>();
        _ = services.AddSingleton<IKeyDerivationAlgorithmStrategy>(
            new MemoizingKeyDerivationStrategy(new Argon2IdKeyDerivationStrategy())
        );
        _ = services.AddSingleton<IKeyDerivationAlgorithmStrategy>(
            new MemoizingKeyDerivationStrategy(new ScryptKeyDerivationStrategy())
        );

        return services;
    }
}
