using BackupZCrypt.Application.Common;
using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.Presentation;

/// <summary>
/// Tests for <see cref="MessageLocalizer"/>.
/// </summary>
public sealed class MessageLocalizerTests
{
    private const string FilePath = "docs/report.txt";

    private static readonly LocalizableMessage Reason = new(MessageCode.ReasonAccessDenied);

    private static readonly PathSample TwoPaths = PathSample.Of(["a.txt", "b.txt"]);

    private static readonly Dictionary<MessageCode, object[]> ArgumentsRaisedWith = new()
    {
        [MessageCode.SourcePathNotExistFormat] = ["/data/documents"],
        [MessageCode.SourceAccessErrorFormat] = [Reason],
        [MessageCode.DestinationDriveNotAccessibleFormat] = ["Z:\\"],
        [MessageCode.DestinationInvalidFormat] = [Reason],
        [MessageCode.InvalidPathFormat] = ["/data/documents", new LocalizableMessage(MessageCode.ReasonPathTooLong)],
        [MessageCode.LowDiskSpaceFormat] = [new ByteCount(1536), new ByteCount(1_048_576)],
        [MessageCode.DestinationExistingFilesFormat] = [12],
        [MessageCode.FileBackupErrorFormat] = [FilePath, Reason],
        [MessageCode.ManifestWriteFailedFormat] = ["The device is not ready."],
        [MessageCode.UnexpectedErrorFormat] = ["Something broke."],
        [MessageCode.IntegrityErrorFormat] = [FilePath, Reason],
        [MessageCode.DecryptionErrorFormat] = [FilePath, Reason],
        [MessageCode.PathMustBeAbsoluteFormat] = ["documents"],
        [MessageCode.PathInvalidCharactersFormat] = ["/data/doc|uments"],
        [MessageCode.SourceLinksSkippedFormat] = [2, TwoPaths],
        [MessageCode.InaccessibleFolderFormat] = ["docs", Reason],
        [MessageCode.SourceInaccessibleFoldersFormat] = [2, TwoPaths],
        [MessageCode.NameCollisionFormat] = [FilePath, "docs/Report.txt"],
        [MessageCode.SourceNameCollisionsFormat] = [2, TwoPaths],
        [MessageCode.SourceUnsupportedNamesFormat] = [2, TwoPaths],
        [MessageCode.UpdateRemovesFilesFormat] = [2, TwoPaths],
        [MessageCode.UpdateSourceMismatchFormat] = [12],
        [MessageCode.RestoreNameNotSupportedFormat] = [FilePath],
        [MessageCode.RestoreNameConflictFormat] = [FilePath, "docs/Report.txt"],
        [MessageCode.RestoreTargetInsideBackupFormat] = [FilePath],
        [MessageCode.DamagedChunksSetAsideFormat] = [3],
        [MessageCode.ReasonIoErrorFormat] = ["The device is not ready."],
        [MessageCode.ManifestUnreadableFormat] = [Reason],
        [MessageCode.UnknownDiskSpaceFormat] = [new ByteCount(1_048_576)],
    };

    /// <summary>
    /// Gets every message code the lower layers can raise, paired with every language the application ships.
    /// </summary>
    public static MatrixTheoryData<MessageCode, string> EveryCodeInEveryLanguage =>
        new(Enum.GetValues<MessageCode>(), ["", "es"]);

    [Fact]
    internal void KnowsTheArgumentsOfEveryCodeThatTakesThem()
    {
        var formatCodes = Enum.GetValues<MessageCode>()
            .Where(static code => code.ToString().EndsWith("Format", StringComparison.Ordinal))
            .Order();

        Assert.Equal(formatCodes, ArgumentsRaisedWith.Keys.Order());
    }

    [Theory]
    [MemberData(nameof(EveryCodeInEveryLanguage))]
    internal void TranslatesEveryCodeWithAPlaceholderForEachArgumentItIsRaisedWith(MessageCode code, string cultureName)
    {
        var arguments = ArgumentsRaisedWith.GetValueOrDefault(code, []);
        var entries = DesktopResources.Of(cultureName);

        Assert.True(entries.TryGetValue(code.ToString(), out var format), $"There is no text for {code}.");
        Assert.False(string.IsNullOrWhiteSpace(format));
        Assert.Equal(Enumerable.Range(0, arguments.Length), FormatPlaceholders.IndicesOf(format));

        using var culture = CultureScope.Use(cultureName);
        var localized = MessageLocalizer.Localize(new LocalizableMessage(code, arguments));

        Assert.Empty(FormatPlaceholders.IndicesOf(localized));
        Assert.DoesNotContain("BackupZCrypt.Application", localized, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(ByteCount), localized, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "The password must be at least 8 characters long.")]
    [InlineData("es-ES", "La contraseña debe tener al menos 8 caracteres.")]
    [InlineData("es-MX", "La contraseña debe tener al menos 8 caracteres.")]
    internal void TranslatesACodeWithoutArgumentsIntoTheUserLanguage(string cultureName, string expected)
    {
        using var culture = CultureScope.Use(cultureName);

        Assert.Equal(expected, MessageLocalizer.Localize(new LocalizableMessage(MessageCode.PasswordTooShort)));
    }

    [Theory]
    [InlineData("", "Could not back up docs/report.txt: access denied")]
    [InlineData("es-ES", "No se pudo copiar docs/report.txt: acceso denegado")]
    internal void TranslatesANestedReasonIntoTheSameLanguageAsTheSentence(string cultureName, string expected)
    {
        using var culture = CultureScope.Use(cultureName);
        var message = new LocalizableMessage(MessageCode.FileBackupErrorFormat, FilePath, Reason);

        Assert.Equal(expected, MessageLocalizer.Localize(message));
    }

    [Theory]
    [InlineData("", "The destination drive may not have enough free space: 1.5 KB available, about 1.0 GB needed.")]
    [InlineData("es-ES", "Es posible que la unidad de destino no tenga espacio suficiente: hay 1,5 KB disponibles y se necesitan aproximadamente 1,0 GB.")]
    internal void WritesAmountsOfStorageWithASizeUnit(string cultureName, string expected)
    {
        using var culture = CultureScope.Use(cultureName);
        var message = new LocalizableMessage(MessageCode.LowDiskSpaceFormat, new ByteCount(1536), new ByteCount(1_073_741_824));

        Assert.Equal(expected, MessageLocalizer.Localize(message));
    }

    [Fact]
    internal void ListsEveryPathOfACompleteSample()
    {
        var message = new LocalizableMessage(MessageCode.SourceLinksSkippedFormat, 2, TwoPaths);

        Assert.Equal(
            "Symbolic links and junctions are not followed or backed up (2): a.txt, b.txt",
            MessageLocalizer.Localize(message)
        );
    }

    [Fact]
    internal void ClosesATruncatedSampleWithAnEllipsis()
    {
        var sample = PathSample.Of([.. Enumerable.Range(1, 7).Select(static i => $"link{i}")]);
        var message = new LocalizableMessage(MessageCode.SourceLinksSkippedFormat, 7, sample);

        Assert.Equal(
            "Symbolic links and junctions are not followed or backed up (7): link1, link2, link3, link4, link5, …",
            MessageLocalizer.Localize(message)
        );
    }

    [Theory]
    [InlineData("", "Damaged chunks set aside: 1,234,567. To repair the affected files, update the backup from the original source folder.")]
    [InlineData("es-ES", "Bloques dañados apartados: 1.234.567. Para reparar los archivos afectados, actualiza la copia desde la carpeta de origen original.")]
    internal void FormatsCountsWithTheCurrentCulture(string cultureName, string expected)
    {
        using var culture = CultureScope.Use(cultureName);

        Assert.Equal(expected, MessageLocalizer.Localize(new LocalizableMessage(MessageCode.DamagedChunksSetAsideFormat, 1_234_567)));
    }

    [Fact]
    internal void FallsBackToTheCodeItselfWhenNoTextExistsForIt()
    {
        const MessageCode Unknown = (MessageCode)9999;

        Assert.Equal("9999", MessageLocalizer.Localize(new LocalizableMessage(Unknown)));
        Assert.Equal("9999", MessageLocalizer.Localize(new LocalizableMessage(Unknown, "ignored")));
    }

    [Fact]
    internal void RejectsAMissingMessage()
    {
        var exception = Assert.Throws<ArgumentNullException>(static () => MessageLocalizer.Localize(null!));

        Assert.Equal("message", exception.ParamName);
    }
}
