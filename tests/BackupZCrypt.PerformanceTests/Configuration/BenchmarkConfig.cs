using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using BenchmarkDotNet.Validators;

namespace BackupZCrypt.PerformanceTests.Configuration;

/// <summary>
/// The configuration every benchmark runs with.
/// </summary>
internal static class BenchmarkConfig
{
    /// <summary>
    /// Builds the configuration: BenchmarkDotNet's defaults, with every job run in this process, a
    /// non-optimized assembly refused, and the <see cref="ThroughputColumn"/> added.
    /// </summary>
    /// <remarks>
    /// The in-process toolchain is applied as a mutator, so it reaches whichever job the command line
    /// picks (<c>--job dry</c>, <c>--job short</c>, or the default) and the jobs the benchmark classes
    /// adjust. Running in process starts in seconds instead of building a separate project per
    /// benchmark, and that project, being generated inside the repository, would fall under its
    /// analyzer and warnings-as-errors settings.
    /// </remarks>
    /// <returns>The configuration.</returns>
    internal static IConfig Create()
    {
        return DefaultConfig.Instance
            .AddJob(Job.Default.WithToolchain(InProcessEmitToolchain.Instance).AsMutator())
            .AddValidator(JitOptimizationsValidator.FailOnError)
            .AddColumn(ThroughputColumn.Instance);
    }
}
