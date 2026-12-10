using System.Diagnostics;
using System.Reflection;

using BackupZCrypt.PerformanceTests.Configuration;

using BenchmarkDotNet.Running;

namespace BackupZCrypt.PerformanceTests;

/// <summary>
/// Runs the benchmarks the command line selects, every one of them with the shared
/// <see cref="BenchmarkConfig"/>.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Refuses a build without JIT optimizations, whose timings would be meaningless, then hands the
    /// arguments to BenchmarkDotNet's switcher.
    /// </summary>
    /// <param name="args">The BenchmarkDotNet command line, such as <c>--filter "*"</c> or <c>--anyCategories Chunking</c>.</param>
    /// <returns>Zero when every selected benchmark ran, and one when the build is not optimized, validation failed, or a benchmark failed.</returns>
    private static int Main(string[] args)
    {
        if (typeof(Program).Assembly.GetCustomAttribute<DebuggableAttribute>() is { IsJITOptimizerDisabled: true })
        {
            Console.Error.WriteLine(
                "The benchmarks only run in a Release build: dotnet run -c Release --project tests/BackupZCrypt.PerformanceTests -- <arguments>"
            );
            return 1;
        }

        var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, BenchmarkConfig.Create());

        return summaries.Any(static summary =>
            summary.HasCriticalValidationErrors || summary.Reports.Any(static report => !report.Success))
            ? 1
            : 0;
    }
}
