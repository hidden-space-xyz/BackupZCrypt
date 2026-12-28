using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the create-backup page over its real view model: what the user types reaches the page, the password
/// feedback and the start button follow the input, the password tools work, and starting writes a real backup and
/// reports it in the operation overlay.
/// </summary>
/// <param name="session">The headless session the page is shown in.</param>
public sealed class CreateBackupViewTests(HeadlessSession session)
{
    [Fact]
    internal async Task FieldsTypedByTheUserReachThePage()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();

            page.Find<TextBox>("CreateSourcePath").TypeText("C:\\Data\\Photos");
            page.Find<TextBox>("CreateDestinationPath").TypeText("E:\\Backups\\Photos");
            page.Find<PasswordTextBox>("CreatePassword").TypeText(TestPasswords.Strong);
            page.Find<PasswordTextBox>("CreateConfirmPassword").TypeText(TestPasswords.Strong);

            Assert.Equal("C:\\Data\\Photos", page.ViewModel.SourcePath);
            Assert.Equal("E:\\Backups\\Photos", page.ViewModel.DestinationPath);
            Assert.Equal(TestPasswords.Strong, page.ViewModel.Password);
            Assert.Equal(TestPasswords.Strong, page.ViewModel.ConfirmPassword);
        });
    }

    [Fact]
    internal async Task StartIsOfferedOnlyOnceEveryInputIsValid()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var start = page.Find<Button>("CreateStartButton");
            var confirm = page.Find<PasswordTextBox>("CreateConfirmPassword");
            var mismatch = MismatchCaption(page);

            Assert.False(start.IsEffectivelyEnabled);
            page.Find<TextBox>("CreateSourcePath").TypeText("C:\\Data\\Photos");
            page.Find<TextBox>("CreateDestinationPath").TypeText("E:\\Backups\\Photos");
            page.Find<PasswordTextBox>("CreatePassword").TypeText(TestPasswords.Strong);
            confirm.TypeText(TestPasswords.Strong[..^1]);

            Assert.False(start.IsEffectivelyEnabled);
            Assert.True(mismatch.IsEffectivelyShown());
            Assert.Contains("mismatch", confirm.Classes);

            confirm.TypeText(TestPasswords.Strong[^1..]);

            Assert.True(start.IsEffectivelyEnabled);
            Assert.False(mismatch.IsVisible);
            Assert.DoesNotContain("mismatch", confirm.Classes);
        });
    }

    [Fact]
    internal async Task PasswordThatBreaksARuleSaysWhichOne()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var password = page.Find<PasswordTextBox>("CreatePassword");

            password.TypeText("abc");
            var hint = RuleHint(page);
            Assert.True(hint.IsEffectivelyShown());
            Assert.Equal(Strings.PasswordHintTooShort, hint.Text);

            password.TypeText("defgh");
            Assert.False(hint.IsVisible);
        });
    }

    [Fact]
    internal async Task StrengthMeterLightsAndColoursItsSegmentsByTheAssessedStrength()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var password = page.Find<PasswordTextBox>("CreatePassword");
            var meter = page.Window.Descendants<Grid>().Single(grid => grid.Children.OfType<Border>().Count(IsMeterSegment) == 5);

            Assert.False(meter.IsVisible);

            password.TypeText(TestPasswords.Weak);
            var weak = MeterReading(meter, page.ViewModel.Strength);

            password.Text = string.Empty;
            password.TypeText(TestPasswords.Strong);
            var strong = MeterReading(meter, page.ViewModel.Strength);

            Assert.True(meter.IsEffectivelyShown());
            Assert.True(strong > weak, $"The strong password lights {strong} segments, the weak one {weak}.");
        });
    }

    [Fact]
    internal async Task MaskedPasswordCannotBeCopiedOrCutUntilRevealed()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var password = page.Find<PasswordTextBox>("CreatePassword");
            var confirm = page.Find<PasswordTextBox>("CreateConfirmPassword");
            var reveal = page.Find<ToggleButton>("CreateRevealPassword");
            password.TypeText(TestPasswords.Strong);
            confirm.TypeText(TestPasswords.Strong);
            await page.Clipboard.SetTextAsync("sentinel");

            page.CopySelectionOf(password);
            Assert.Equal("sentinel", await page.Clipboard.TryGetTextAsync());
            page.Press(Key.X, PhysicalKey.X, RawInputModifiers.Control);
            Assert.Equal("sentinel", await page.Clipboard.TryGetTextAsync());
            Assert.Empty(page.Services.Clipboard.Writes);
            Assert.Equal(TestPasswords.Strong, password.Text);

            reveal.MouseClick();
            Assert.True(page.ViewModel.RevealPassword);
            Assert.All([password, confirm], box => Assert.Equal(('\0', true), (box.PasswordChar, box.RevealPassword)));
            page.CopySelectionOf(confirm);
            Assert.Equal([TestPasswords.Strong], page.Services.Clipboard.Writes);

            reveal.MouseClick();
            Assert.All([password, confirm], box => Assert.Equal(('●', false), (box.PasswordChar, box.RevealPassword)));
        });
    }

    [Fact]
    internal async Task RevealedPasswordIsCopiedAndCutOnlyAsASecret()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var password = page.Find<PasswordTextBox>("CreatePassword");
            password.TypeText(TestPasswords.Strong);
            page.Find<ToggleButton>("CreateRevealPassword").MouseClick();
            await page.Clipboard.SetTextAsync("sentinel");

            page.CopySelectionOf(password);
            Assert.Equal([TestPasswords.Strong], page.Services.Clipboard.Writes);
            Assert.Equal(TestPasswords.Strong, page.ViewModel.Password);

            page.Press(Key.X, PhysicalKey.X, RawInputModifiers.Control);
            Assert.Equal([TestPasswords.Strong, TestPasswords.Strong], page.Services.Clipboard.Writes);
            Assert.True(string.IsNullOrEmpty(page.ViewModel.Password));
            Assert.Equal("sentinel", await page.Clipboard.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task GenerateFillsBothFieldsWithTheSameMaskedPassword()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var password = page.Find<PasswordTextBox>("CreatePassword");
            var confirm = page.Find<PasswordTextBox>("CreateConfirmPassword");
            page.Find<ToggleButton>("CreateRevealPassword").MouseClick();

            page.Find<Button>("CreateGeneratePassword").MouseClick();

            Assert.Equal(50, password.Text?.Length);
            Assert.Equal(password.Text, confirm.Text);
            Assert.Equal(page.ViewModel.Password, password.Text);
            Assert.All([password, confirm], box => Assert.Equal('●', box.PasswordChar));
            Assert.False(MismatchCaption(page).IsVisible);
        });
    }

    [Fact]
    internal async Task CopyButtonPutsThePasswordOnTheClipboardAsASecret()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var copy = page.Find<Button>("CreateCopyPassword");

            Assert.False(copy.IsEffectivelyEnabled);
            page.Find<PasswordTextBox>("CreatePassword").TypeText(TestPasswords.Strong);
            Assert.True(copy.IsEffectivelyEnabled);

            copy.MouseClick();

            Assert.Equal([TestPasswords.Strong], page.Services.Clipboard.Writes);
        });
    }

    [Fact]
    internal async Task CopyButtonSaysUnderThePasswordWhenItWasNotCopied()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var copy = page.Find<Button>("CreateCopyPassword");
            page.Find<PasswordTextBox>("CreatePassword").TypeText(TestPasswords.Strong);
            page.Services.Clipboard.IsBusy = true;

            copy.MouseClick();

            var hint = RuleHint(page);
            Assert.True(hint.IsEffectivelyShown());
            Assert.Equal(Strings.CopyPasswordFailed, hint.Text);
            Assert.Empty(page.Services.Clipboard.Writes);

            page.Services.Clipboard.IsBusy = false;
            copy.MouseClick();

            Assert.False(hint.IsVisible);
            Assert.Equal([TestPasswords.Strong], page.Services.Clipboard.Writes);
        });
    }

    [Fact]
    internal async Task FolderButtonsFillThePathsWithTheFoldersPicked()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            page.Services.FilePicker.Enqueue("C:\\Data\\Photos");
            page.Services.FilePicker.Enqueue(null);

            page.Find<Button>("CreatePickSourceFolder").MouseClick();
            page.Find<Button>("CreatePickDestinationFolder").MouseClick();

            Assert.Equal("C:\\Data\\Photos", page.Find<TextBox>("CreateSourcePath").Text);
            Assert.True(string.IsNullOrEmpty(page.Find<TextBox>("CreateDestinationPath").Text));
            Assert.Equal([Strings.PickFolderTitle, Strings.PickFolderTitle], page.Services.FilePicker.Titles);
        });
    }

    [Fact]
    internal async Task ActionBarNamesTheAlgorithmsNewBackupsUse()
    {
        var shown = await session.RunAsync(async () =>
        {
            using var page = await ShowAsync(page =>
            {
                page.Services.Store.Seed(
                    new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.None)
                );
                return Task.CompletedTask;
            });

            return page.Window.Descendants<TextBlock>()
                .Where(text => text.Classes.Contains("specValue"))
                .Select(text => text.Text)
                .ToList();
        });

        Assert.Equal(
            [
                AlgorithmMetadataProvider.GetName(EncryptionAlgorithm.XChaCha20Poly1305),
                AlgorithmMetadataProvider.GetName(KeyDerivationAlgorithm.Scrypt),
                AlgorithmMetadataProvider.GetName(CompressionMode.None),
            ],
            shown
        );
    }

    [Fact]
    internal async Task StartWritesTheBackupReportsItAndForgetsThePasswords()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var source = page.WriteSource();
            var destination = page.Files.CreateDirectory("archive");
            FillIn(page, source, destination, TestPasswords.Strong);

            page.Find<Button>("CreateStartButton").MouseClick();
            await UiWait.CompletionAsync(page.ViewModel.StartCommand.ExecutionTask!, "the backup finishes");

            var overlay = await page.WaitForOverlayAsync();
            Assert.True(overlay.FindControl<Panel>("ResultPanel")?.IsVisible);
            Assert.Equal(Strings.ResultSuccessTitle, overlay.ByAutomationId<TextBlock>("OperationResultTitle").Text);
            Assert.True(File.Exists(Path.Join(destination, "manifest.bzc")));
            Assert.All(
                [page.Find<PasswordTextBox>("CreatePassword"), page.Find<PasswordTextBox>("CreateConfirmPassword")],
                box => Assert.True(string.IsNullOrEmpty(box.Text))
            );

            await page.CloseOverlayAsync();
            Assert.False(page.Find<Button>("CreateStartButton").IsEffectivelyEnabled);
        });
    }

    [Fact]
    internal async Task RunningBackupShowsItsProgressAndCannotBeStartedTwice()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var source = page.WriteSource();
            var destination = page.Files.CreateDirectory("archive");
            var start = page.Find<Button>("CreateStartButton");
            FillIn(page, source, destination, TestPasswords.Strong);
            page.Services.Operations.Close(new BackupStatus(1, 3, 25, 100, TimeSpan.FromSeconds(1)));

            start.MouseClick();
            await UiWait.CompletionAsync(page.Services.Operations.WaitUntilHeldAsync(), "the backup is running");
            var overlay = await page.WaitForOverlayAsync();
            await UiWait.UntilAsync(
                () => overlay.Descendants<TextBlock>().Any(text => text.Text == "25%" && text.IsEffectivelyShown()),
                "the reported progress is shown"
            );

            Assert.True(overlay.FindControl<StackPanel>("RunningPanel")?.IsVisible);
            Assert.False(start.IsEffectivelyEnabled);
            Assert.False(Directory.EnumerateFileSystemEntries(destination).Any());

            page.Services.Operations.Open();
            await UiWait.CompletionAsync(page.ViewModel.StartCommand.ExecutionTask!, "the backup finishes");
            await UiWait.UntilAsync(() => overlay.FindControl<Panel>("ResultPanel")?.IsVisible == true, "the result is shown");
            Assert.True(File.Exists(Path.Join(destination, "manifest.bzc")));
        });
    }

    [Fact]
    internal async Task EnterStartsTheBackupAndAWeakPasswordIsConfirmedBeforeAnythingIsWritten()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var source = page.WriteSource();
            var destination = page.Files.CreateDirectory("archive");
            FillIn(page, source, destination, TestPasswords.Weak);

            page.Press(Key.Enter, PhysicalKey.Enter);
            await UiWait.CompletionAsync(page.ViewModel.StartCommand.ExecutionTask!, "the warnings are raised");

            var overlay = await page.WaitForOverlayAsync();
            Assert.True(overlay.FindControl<StackPanel>("WarningsPanel")?.IsVisible);
            Assert.Contains(
                MessageLocalizer.Localize(new LocalizableMessage(MessageCode.WeakPasswordWarning)),
                overlay.ByAutomationId<ItemsControl>("OperationWarnings").Descendants<TextBlock>().Select(text => text.Text)
            );
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));

            overlay.ByAutomationId<Button>("OperationContinueButton").MouseClick();
            await UiWait.UntilAsync(() => overlay.FindControl<Panel>("ResultPanel")?.IsVisible == true, "the result is shown");

            Assert.Equal(Strings.ResultSuccessTitle, overlay.ByAutomationId<TextBlock>("OperationResultTitle").Text);
            Assert.True(File.Exists(Path.Join(destination, "manifest.bzc")));
            await page.CloseOverlayAsync();
        });
    }

    [Fact]
    internal async Task StartIsTheDefaultButtonOnlyWhileThePageIsShown()
    {
        await session.RunAsync(async () =>
        {
            using var page = await ShowAsync();
            var start = page.Find<Button>("CreateStartButton");

            Assert.True(start.IsDefault);
            page.ViewModel.IsActivePage = false;
            Assert.False(start.IsDefault);
        });
    }

    private static Task<PageHost<CreateBackupViewModel>> ShowAsync(Func<PageHost<CreateBackupViewModel>, Task>? arrange = null)
    {
        return PageHost<CreateBackupViewModel>.ShowAsync(() => new CreateBackupView(), arrange);
    }

    private static void FillIn(PageHost<CreateBackupViewModel> page, string source, string destination, string password)
    {
        page.Find<TextBox>("CreateSourcePath").TypeText(source);
        page.Find<TextBox>("CreateDestinationPath").TypeText(destination);
        page.Find<PasswordTextBox>("CreatePassword").TypeText(password);
        page.Find<PasswordTextBox>("CreateConfirmPassword").TypeText(password);
    }

    private static TextBlock MismatchCaption(PageHost<CreateBackupViewModel> page)
    {
        return page.Window.Descendants<TextBlock>().Single(text => text.Text == Strings.PasswordMismatch);
    }

    private static TextBlock RuleHint(PageHost<CreateBackupViewModel> page)
    {
        return page.Window.Descendants<TextBlock>()
            .Single(text => text.Classes.Contains("caption") && text.Text == page.ViewModel.PasswordRuleHint);
    }

    private static bool IsMeterSegment(Border border)
    {
        return border.Classes.Contains("meterSegment");
    }

    private static int MeterReading(Grid meter, PasswordStrength strength)
    {
        string[] bands = ["strength-danger", "strength-warning", "strength-good", "strength-strong"];
        var expectedBand = strength switch
        {
            PasswordStrength.Fair => "strength-warning",
            PasswordStrength.Good => "strength-good",
            PasswordStrength.Strong => "strength-strong",
            _ => "strength-danger",
        };
        var lit = meter.Descendants<Border>().Where(IsMeterSegment).Select(segment => segment.Classes.Contains("lit")).ToList();

        Assert.Equal([expectedBand], bands.Where(meter.Classes.Contains));
        Assert.Equal([.. Enumerable.Range(1, 5).Select(level => level <= (int)strength + 1)], lit);
        return lit.Count(isLit => isLit);
    }
}
