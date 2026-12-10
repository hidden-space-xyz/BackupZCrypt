using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Desktop;
using BackupZCrypt.TestUtilities.Fakes;

using NSubstitute;
using NSubstitute.Core;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Builds the pages of the shell over substituted backup operations and password service, an in-memory
/// settings store, and fake folder picker and clipboard, so a test controls every outcome a page sees.
/// </summary>
internal sealed class PageHarness
{
    /// <summary>
    /// The folder the operations read from.
    /// </summary>
    public const string SourceFolder = "/data/documents";

    /// <summary>
    /// The folder that holds the backup.
    /// </summary>
    public const string BackupFolder = "/backups/documents";

    /// <summary>
    /// The folder a restore writes to.
    /// </summary>
    public const string RestoreFolder = "/restored/documents";

    /// <summary>
    /// Initializes a new instance of the <see cref="PageHarness"/> class, with every backup path detected
    /// as an encrypted backup.
    /// </summary>
    public PageHarness()
    {
        this.Operations
            .DetectManifestKindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ManifestKind.Encrypted);
    }

    /// <summary>
    /// Gets the substituted backup operations.
    /// </summary>
    public IBackupOperations Operations { get; } = Substitute.For<IBackupOperations>();

    /// <summary>
    /// Gets the settings store the pages load and save through.
    /// </summary>
    public InMemorySettingsStore Settings { get; } = new();

    /// <summary>
    /// Gets the folder picker.
    /// </summary>
    public FakeFilePickerService FilePicker { get; } = new();

    /// <summary>
    /// Gets the clipboard.
    /// </summary>
    public FakeClipboardService Clipboard { get; } = new();

    /// <summary>
    /// Gets the substituted password service.
    /// </summary>
    public IPasswordService Passwords { get; } = Substitute.For<IPasswordService>();

    /// <summary>
    /// Gets or sets the catalog of algorithms the pages offer.
    /// </summary>
    public IAlgorithmCatalog Catalog { get; set; } = TestAlgorithmCatalog.Complete;

    /// <summary>
    /// Builds the create-backup page.
    /// </summary>
    /// <returns>The page.</returns>
    public CreateBackupViewModel CreatePage()
    {
        return new(this.Operations, this.Settings, this.FilePicker, this.Clipboard, this.Passwords, this.Catalog);
    }

    /// <summary>
    /// Builds the update-backup page.
    /// </summary>
    /// <returns>The page.</returns>
    public UpdateBackupViewModel UpdatePage()
    {
        return new(this.Operations, this.Settings, this.FilePicker);
    }

    /// <summary>
    /// Builds the restore-backup page.
    /// </summary>
    /// <returns>The page.</returns>
    public RestoreBackupViewModel RestorePage()
    {
        return new(this.Operations, this.Settings, this.FilePicker);
    }

    /// <summary>
    /// Builds the verify-backup page.
    /// </summary>
    /// <returns>The page.</returns>
    public VerifyBackupViewModel VerifyPage()
    {
        return new(this.Operations, this.Settings, this.FilePicker);
    }

    /// <summary>
    /// Builds the settings page.
    /// </summary>
    /// <returns>The page.</returns>
    public SettingsViewModel SettingsPage()
    {
        return new(this.Settings, this.Catalog);
    }

    /// <summary>
    /// Builds the help page.
    /// </summary>
    /// <returns>The page.</returns>
    public AboutViewModel AboutPage()
    {
        return new(this.Catalog);
    }

    /// <summary>
    /// Builds one of the operation pages.
    /// </summary>
    /// <param name="kind">The page to build.</param>
    /// <returns>The page.</returns>
    public OperationViewModelBase Page(PageKind kind)
    {
        return kind switch
        {
            PageKind.Create => this.CreatePage(),
            PageKind.Update => this.UpdatePage(),
            PageKind.Restore => this.RestorePage(),
            PageKind.Verify => this.VerifyPage(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    /// <summary>
    /// Makes every backup operation answer its first call with <paramref name="outcome"/> and its later
    /// calls with <paramref name="laterOutcomes"/>, one per call, repeating the last.
    /// </summary>
    /// <param name="outcome">The outcome of the first call, possibly still pending.</param>
    /// <param name="laterOutcomes">The outcomes of the later calls.</param>
    public void AnswerEveryOperationWith(Task<Result<BackupOutcome>> outcome, params Task<Result<BackupOutcome>>[] laterOutcomes)
    {
        this.Operations.CreateAsync(default!, default, default).ReturnsForAnyArgs(outcome, laterOutcomes);
        this.Operations.UpdateAsync(default!, default, default).ReturnsForAnyArgs(outcome, laterOutcomes);
        this.Operations.RestoreAsync(default!, default, default).ReturnsForAnyArgs(outcome, laterOutcomes);
        this.Operations.VerifyAsync(default!, default, default).ReturnsForAnyArgs(outcome, laterOutcomes);
    }

    /// <summary>
    /// Makes every backup operation answer through <paramref name="answer"/>, which sees the arguments of each call.
    /// </summary>
    /// <param name="answer">Produces the outcome of a call from its arguments.</param>
    public void AnswerEveryOperationWith(Func<CallInfo, Task<Result<BackupOutcome>>> answer)
    {
        this.Operations.CreateAsync(default!, default, default).ReturnsForAnyArgs(answer);
        this.Operations.UpdateAsync(default!, default, default).ReturnsForAnyArgs(answer);
        this.Operations.RestoreAsync(default!, default, default).ReturnsForAnyArgs(answer);
        this.Operations.VerifyAsync(default!, default, default).ReturnsForAnyArgs(answer);
    }

    /// <summary>
    /// Gets the requests of the given type the page sent to the backup operations, in the order sent.
    /// </summary>
    /// <typeparam name="TRequest">The request type, which tells the operation apart.</typeparam>
    /// <returns>The requests.</returns>
    public IReadOnlyList<TRequest> RequestsOf<TRequest>()
    {
        return [.. this.Operations.ReceivedCalls().Select(static call => call.GetArguments()[0]).OfType<TRequest>()];
    }

    /// <summary>
    /// Fills in every input the page needs to start: the folders it uses and a valid password, confirmed
    /// on the create page.
    /// </summary>
    /// <param name="page">The page to fill in.</param>
    public static void FillValidInputs(OperationViewModelBase page)
    {
        switch (page)
        {
            case CreateBackupViewModel create:
                create.SourcePath = SourceFolder;
                create.DestinationPath = BackupFolder;
                create.Password = TestPasswords.Strong;
                create.ConfirmPassword = TestPasswords.Strong;
                break;
            case UpdateBackupViewModel update:
                update.SourcePath = SourceFolder;
                update.DestinationPath = BackupFolder;
                update.Password = TestPasswords.Strong;
                break;
            case RestoreBackupViewModel restore:
                restore.SourcePath = BackupFolder;
                restore.DestinationPath = RestoreFolder;
                restore.Password = TestPasswords.Strong;
                break;
            case VerifyBackupViewModel verify:
                verify.SourcePath = BackupFolder;
                verify.Password = TestPasswords.Strong;
                break;
            default:
                throw new ArgumentException($"Unknown page {page.GetType().Name}.", nameof(page));
        }
    }
}
