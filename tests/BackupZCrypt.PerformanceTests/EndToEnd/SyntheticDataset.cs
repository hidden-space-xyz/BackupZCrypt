using System.Globalization;

using BackupZCrypt.PerformanceTests.Support;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.PerformanceTests.EndToEnd;

/// <summary>
/// The folder the end-to-end benchmarks back up: many small files and a few large ones, about ten
/// mebibytes in all, mixing content that compresses with content that does not, and extensions the
/// automatic compression mode compresses with ones it stores as they are.
/// </summary>
/// <remarks>
/// The small files cycle through six sizes from 1 to 32 KiB across sixteen folders, as documents,
/// settings, and thumbnails; the large ones are a video, an unknown binary format, and a log of 2 MiB
/// each, which the chunker cuts into several chunks. The content is the same on every run.
/// </remarks>
internal static class SyntheticDataset
{
    /// <summary>
    /// The number of small files.
    /// </summary>
    internal const int SmallFileCount = 384;

    /// <summary>
    /// The number of large files.
    /// </summary>
    internal const int LargeFileCount = 3;

    /// <summary>
    /// The number of files in the dataset.
    /// </summary>
    internal const int FileCount = SmallFileCount + LargeFileCount;

    /// <summary>
    /// The length of each large file (2 MiB).
    /// </summary>
    internal const int LargeFileLength = 2 * 1024 * 1024;

    /// <summary>
    /// The total length of the small files: <see cref="SmallFileCount"/> files cycling through
    /// <see cref="SmallFileKibibytes"/>, whose sum is 63 KiB.
    /// </summary>
    internal const long SmallFileBytes = SmallFileCount / 6 * 63 * 1024L;

    /// <summary>
    /// The total length of the files in the dataset.
    /// </summary>
    internal const long TotalBytes = SmallFileBytes + ((long)LargeFileCount * LargeFileLength);

    /// <summary>
    /// The lengths, in kibibytes, the small files cycle through.
    /// </summary>
    private static readonly int[] SmallFileKibibytes = [1, 2, 4, 8, 16, 32];

    /// <summary>
    /// The extensions the small files cycle through, with the kind of content each holds.
    /// </summary>
    private static readonly (string Extension, ChunkContent Content)[] SmallFileKinds =
    [
        (".txt", ChunkContent.Text),
        (".json", ChunkContent.Text),
        (".jpg", ChunkContent.Random),
    ];

    /// <summary>
    /// The large files, with the kind of content each holds.
    /// </summary>
    private static readonly (string RelativePath, ChunkContent Content)[] LargeFiles =
    [
        ("media/holiday.mp4", ChunkContent.Random),
        ("data/records.bin", ChunkContent.Random),
        ("logs/service.log", ChunkContent.Text),
    ];

    /// <summary>
    /// Writes the dataset into a folder of a temporary directory.
    /// </summary>
    /// <param name="directory">The temporary directory.</param>
    /// <param name="folder">The folder, relative to <paramref name="directory"/>, the dataset is written into.</param>
    /// <returns>The absolute path of the folder.</returns>
    /// <exception cref="InvalidOperationException">The written files do not add up to <see cref="TotalBytes"/>.</exception>
    internal static string Write(TemporaryDirectory directory, string folder)
    {
        long written = 0;

        for (var index = 0; index < SmallFileCount; index++)
        {
            var (extension, content) = SmallFileKinds[index % SmallFileKinds.Length];
            var length = SmallFileKibibytes[index % SmallFileKibibytes.Length] * 1024;
            var relativePath = string.Create(
                CultureInfo.InvariantCulture,
                $"{folder}/projects/project-{index % 16:D2}/file-{index:D4}{extension}"
            );

            written += new FileInfo(directory.WriteFile(relativePath, content.Generate(length, seed: index))).Length;
        }

        for (var index = 0; index < LargeFiles.Length; index++)
        {
            var (relativePath, content) = LargeFiles[index];
            var path = directory.WriteFile($"{folder}/{relativePath}", content.Generate(LargeFileLength, seed: 10_000 + index));
            written += new FileInfo(path).Length;
        }

        return written == TotalBytes
            ? directory.Combine(folder)
            : throw new InvalidOperationException($"The dataset holds {written} bytes instead of {TotalBytes}.");
    }
}
