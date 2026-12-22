using System.Globalization;
using System.Reflection;

using BenchmarkDotNet.Running;

namespace BackupZCrypt.PerformanceTests.Configuration;

/// <summary>
/// Declares how many payload bytes one invocation of each benchmark of a class processes, so the
/// <see cref="ThroughputColumn"/> can turn its mean time into a throughput: either a fixed number of
/// bytes, or the value of an integer parameter that holds it.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class ThroughputAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ThroughputAttribute"/> class for benchmarks that
    /// always process the same number of bytes.
    /// </summary>
    /// <param name="bytesPerOperation">The bytes one invocation processes.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytesPerOperation"/> is not positive.</exception>
    public ThroughputAttribute(long bytesPerOperation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytesPerOperation);

        this.BytesPerOperation = bytesPerOperation;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ThroughputAttribute"/> class for benchmarks whose
    /// bytes per invocation are the value of one of their parameters.
    /// </summary>
    /// <param name="parameterName">The name of the integer parameter that holds the bytes one invocation processes.</param>
    /// <exception cref="ArgumentException"><paramref name="parameterName"/> is <see langword="null"/> or whitespace.</exception>
    public ThroughputAttribute(string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parameterName);

        this.ParameterName = parameterName;
    }

    /// <summary>
    /// Gets the fixed number of bytes one invocation processes, or zero when a parameter holds it.
    /// </summary>
    public long BytesPerOperation { get; }

    /// <summary>
    /// Gets the name of the parameter that holds the bytes one invocation processes, or
    /// <see langword="null"/> when the number is fixed.
    /// </summary>
    public string? ParameterName { get; }

    /// <summary>
    /// Returns the bytes one invocation of a benchmark case processes, as its class declares them.
    /// </summary>
    /// <param name="benchmarkCase">The benchmark case.</param>
    /// <returns>The bytes, or <see langword="null"/> when the class declares no throughput.</returns>
    /// <exception cref="InvalidOperationException">The declared parameter is missing or does not hold an integer.</exception>
    internal static long? BytesFor(BenchmarkCase benchmarkCase)
    {
        var declaration = benchmarkCase.Descriptor.Type.GetCustomAttribute<ThroughputAttribute>();

        if (declaration is null)
        {
            return null;
        }

        if (declaration.ParameterName is not { } parameterName)
        {
            return declaration.BytesPerOperation;
        }

        var parameter = benchmarkCase.Parameters.Items.FirstOrDefault(item => item.Name == parameterName);

        return parameter?.Value is IConvertible value
            ? value.ToInt64(CultureInfo.InvariantCulture)
            : throw new InvalidOperationException(
                $"{benchmarkCase.Descriptor.Type.Name} declares its throughput by the parameter {parameterName}, "
                    + "which it does not have as an integer."
            );
    }
}
