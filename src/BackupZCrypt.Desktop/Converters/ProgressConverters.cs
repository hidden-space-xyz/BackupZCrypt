using System.Globalization;

using Avalonia.Data.Converters;

namespace BackupZCrypt.Desktop.Converters;

/// <summary>
/// Converters that draw an operation's progress as the segments of the chunk meter in the operation dialog.
/// </summary>
internal static class ProgressConverters
{
    /// <summary>
    /// The converter from a percentage to one flag per segment of the meter, set once the progress has
    /// filled that segment; the converter parameter is the number of segments.
    /// </summary>
    public static readonly FuncValueConverter<double, string?, IReadOnlyList<bool>> ToSegments = new(
        static (percent, count) => Segments(percent, count)
    );

    /// <summary>
    /// The segments drawn last, returned again while none of them changes.
    /// </summary>
    private static bool[] lastSegments = [];

    /// <summary>
    /// Splits a percentage into the given number of segments, setting those the progress has fully filled.
    /// </summary>
    /// <remarks>
    /// The meter rebuilds the controls of all its segments whenever it is given another array, and the progress
    /// changes far more often than a segment does, so the same array is returned until one does. It is shared, so
    /// it must not be written to.
    /// </remarks>
    /// <param name="percent">The progress, from 0 to 100; values outside that range are clamped.</param>
    /// <param name="count">The number of segments, as invariant text.</param>
    /// <returns>
    /// One flag per segment, the filled ones first; empty when <paramref name="count"/> is not a positive whole
    /// number.
    /// </returns>
    internal static bool[] Segments(double percent, string? count)
    {
        if (
            !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var total)
            || total <= 0
        )
        {
            return [];
        }

        var progress = double.IsNaN(percent) ? 0 : Math.Clamp(percent, 0, 100);
        var filled = (int)Math.Floor(progress / 100 * total);

        var segments = lastSegments;

        if (segments.Length != total || segments.AsSpan().Count(true) != filled)
        {
            segments = new bool[total];
            Array.Fill(segments, true, 0, filled);
            lastSegments = segments;
        }

        return segments;
    }
}
