using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Desktop.Assets;
using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels.Operations;
using BackupZCrypt.Desktop.Views;
using BackupZCrypt.UITests.Headless;
using BackupZCrypt.UITests.Hosting;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests the operation overlay against a scripted operation: the panel it shows in each phase, what each panel
/// displays, what its buttons and keys do, and how it keeps the page underneath out of reach while it is open.
/// </summary>
/// <param name="session">The headless session the overlay is shown in.</param>
public sealed class OperationDialogTests(HeadlessSession session)
{
    private static readonly Size SmallestWindow = new(960, 640);

    private static readonly BackupStatus HalfDone = new(1, 4, 50, 100, TimeSpan.FromSeconds(5));

    [Fact]
    internal async Task RunningOperationShowsOnlyTheProgressWithItsPercentageAndLitSegments()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold(HalfDone);

            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);
            await UiWait.CompletionAsync(step.Started, "the operation starts");
            await UiWait.UntilAsync(() => operation.ProgressValue == 50, "the reported progress arrives");

            Assert.Equal((true, false, false), page.VisiblePanels);
            Assert.Contains("50%", page.ShownTexts);
            Assert.Contains(operation.ProgressText, page.ShownTexts);
            Assert.Contains(operation.ElapsedText, page.ShownTexts);
            Assert.Equal((16, 32), page.Segments);
            Assert.False(page.Dialog.Descendants<ProgressBar>().Single().IsEffectivelyShown());
            Assert.True(page.Find<Button>("OperationCancelButton").IsEffectivelyEnabled);

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");
        });
    }

    [Fact]
    internal async Task SegmentsAreRebuiltOnlyWhenTheProgressLightsAnotherOne()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold(HalfDone);
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);
            await UiWait.CompletionAsync(step.Started, "the operation starts");
            await UiWait.UntilAsync(() => page.Segments == (16, 32), "the reported progress is drawn");
            var prepared = 0;
            page.Dialog.Descendants<ItemsControl>().Single(list => list.Classes.Contains("chunks")).ContainerPrepared += (_, _) => prepared++;

            step.Report(new BackupStatus(1, 4, 53, 100, TimeSpan.FromSeconds(6)));
            await UiWait.UntilAsync(() => operation.ProgressValue == 53, "progress within the same segment arrives");
            Assert.Equal(0, prepared);
            Assert.Equal((16, 32), page.Segments);

            step.Report(new BackupStatus(2, 4, 54, 100, TimeSpan.FromSeconds(7)));
            await UiWait.UntilAsync(() => page.Segments == (17, 32), "progress that fills another segment is drawn");
            Assert.Equal(32, prepared);

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");
        });
    }

    [Fact]
    internal async Task OperationOfUnknownSizeShowsAnIndeterminateBarInsteadOfThePercentage()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold();

            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);
            await UiWait.CompletionAsync(step.Started, "the operation starts");

            var bar = page.Dialog.Descendants<ProgressBar>().Single();
            Assert.True(bar.IsEffectivelyShown());
            Assert.True(bar.IsIndeterminate);
            Assert.DoesNotContain(page.ShownTexts, text => text.EndsWith('%'));
            Assert.Equal((0, 0), page.Segments);

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal async Task CancellingTheRunShowsTheCancelledResult(bool withEscape)
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold(HalfDone);
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);
            await UiWait.CompletionAsync(step.Started, "the operation starts");

            if (withEscape)
            {
                page.Host.Window.PressKey(Key.Escape, PhysicalKey.Escape);
            }
            else
            {
                page.Find<Button>("OperationCancelButton").MouseClick();
            }

            await UiWait.CompletionAsync(running, "the cancelled outcome is shown");

            Assert.True(step.Cancelled.IsCompleted);
            Assert.Equal((false, false, true), page.VisiblePanels);
            Assert.Equal(Strings.ResultCancelled, page.Find<TextBlock>("OperationResultTitle").Text);
            Assert.Equal((false, true), page.ResultIcons);
            Assert.False(page.Dialog.Descendants<Border>().Single(border => border.Classes.Contains("resultStats")).IsEffectivelyShown());
            Assert.Equal((false, true), page.CloseButtonClasses);
        });
    }

    [Fact]
    internal async Task WarningsAreListedAndContinuingRunsTheOperationAgainPastThem()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.Warned(MessageCode.WeakPasswordWarning, MessageCode.FatFileSystemWarning));
            var proceeding = script.ThenHold();
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the warnings are shown");
            using var page = new DialogOverPage(operation);

            Assert.Equal((false, true, false), page.VisiblePanels);
            Assert.Equal(
                [
                    MessageLocalizer.Localize(new LocalizableMessage(MessageCode.WeakPasswordWarning)),
                    MessageLocalizer.Localize(new LocalizableMessage(MessageCode.FatFileSystemWarning)),
                ],
                page.ItemTexts("OperationWarnings")
            );

            page.Find<Button>("OperationContinueButton").MouseClick();
            await UiWait.CompletionAsync(proceeding.Started, "the operation runs again");
            Assert.Equal((true, false, false), page.VisiblePanels);

            proceeding.Complete(ScriptedOperation.Succeeded());
            await UiWait.UntilAsync(() => operation.Phase is OperationPhase.Completed, "the outcome is shown");
            Assert.Equal((false, false, true), page.VisiblePanels);
            Assert.Equal([false, true], script.ProceedFlags);
        });
    }

    [Fact]
    internal async Task EnterNeverConfirmsWarningsWhileEscapeDismissesThem()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.Warned(MessageCode.WeakPasswordWarning));
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the warnings are shown");
            using var page = new DialogOverPage(operation);

            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);
            Assert.Equal(OperationPhase.AwaitingConfirmation, operation.Phase);
            Assert.Equal((false, true, false), page.VisiblePanels);

            page.Host.Window.PressKey(Key.Escape, PhysicalKey.Escape);
            Assert.Equal(OperationPhase.Idle, operation.Phase);
            Assert.Contains("closing", page.Dialog.Classes);
            Assert.Equal((false, true, false), page.VisiblePanels);

            await UiWait.CompletionAsync(page.Dialog.Completion, "the overlay finishes closing");
            Assert.Equal([false], script.ProceedFlags);
        });
    }

    [Fact]
    internal async Task EnterOnAFocusedContinueButtonConfirmsTheWarnings()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.Warned(MessageCode.WeakPasswordWarning));
            var proceeding = script.ThenHold();
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the warnings are shown");
            using var page = new DialogOverPage(operation);

            Assert.True(page.Find<Button>("OperationContinueButton").Focus());
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);

            await UiWait.CompletionAsync(proceeding.Started, "the operation runs again");
            Assert.Equal([false, true], script.ProceedFlags);

            proceeding.Complete(ScriptedOperation.Succeeded());
            await UiWait.UntilAsync(() => operation.Phase is OperationPhase.Completed, "the outcome is shown");
        });
    }

    [Fact]
    internal async Task EnterAndOtherKeysLeaveARunningOperationAlone()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold();
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);
            await UiWait.CompletionAsync(step.Started, "the operation starts");

            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);
            page.Host.Window.PressKey(Key.Space, PhysicalKey.Space);
            page.Host.Window.PressKey(Key.A, PhysicalKey.A);

            Assert.False(step.Cancelled.IsCompleted);
            Assert.Equal(OperationPhase.Running, operation.Phase);
            Assert.Equal((true, false, false), page.VisiblePanels);

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");
        });
    }

    [Fact]
    internal async Task KeysPressedWhileTheOverlayAnimatesOutAreIgnored()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.Succeeded());
            var next = script.ThenHold();
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the outcome is shown");
            using var page = new DialogOverPage(operation);
            page.Host.Window.PressKey(Key.Escape, PhysicalKey.Escape);
            Assert.Contains("closing", page.Dialog.Classes);

            var running = operation.RunAsync(script.Run());
            await UiWait.CompletionAsync(next.Started, "another operation starts");
            page.Host.Window.PressKey(Key.Escape, PhysicalKey.Escape);

            Assert.False(next.Cancelled.IsCompleted);
            Assert.Equal((false, false, true), page.VisiblePanels);

            next.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the second outcome is reached");
            await UiWait.CompletionAsync(page.Dialog.Completion, "the overlay finishes closing");
        });
    }

    [Fact]
    internal async Task DismissingWarningsDropsTheOperationAndClosesTheOverlay()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.Warned(MessageCode.WeakPasswordWarning));
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the warnings are shown");
            using var page = new DialogOverPage(operation);

            page.Find<Button>("OperationDismissWarningsButton").MouseClick();

            Assert.Equal(OperationPhase.Idle, operation.Phase);
            Assert.Empty(operation.Warnings);
            Assert.False(page.Dialog.Completion.IsCompleted);
            await UiWait.CompletionAsync(page.Dialog.Completion, "the overlay finishes closing");
            Assert.Equal([false], script.ProceedFlags);
        });
    }

    [Fact]
    internal async Task SuccessfulResultShowsItsDetailsAndAPrimaryCloseButton()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(
                ScriptedOperation.Succeeded(update: new UpdateSummary(5, 2), warnings: [MessageCode.FatFileSystemWarning])
            );
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the outcome is shown");
            using var page = new DialogOverPage(operation);

            Assert.Equal((false, false, true), page.VisiblePanels);
            Assert.Equal(ScriptedOperation.SuccessTitle, page.Find<TextBlock>("OperationResultTitle").Text);
            Assert.Equal((true, false), page.ResultIcons);
            Assert.All(
                [operation.ResultFiles, operation.ResultUpdateDetails, operation.ResultDuration, operation.ResultSize],
                detail =>
                {
                    Assert.NotEmpty(detail);
                    Assert.Contains(detail, page.ShownTexts);
                }
            );
            Assert.Equal(
                [MessageLocalizer.Localize(new LocalizableMessage(MessageCode.FatFileSystemWarning))],
                page.ItemTexts("OperationResultWarnings")
            );
            Assert.False(page.Find<ItemsControl>("OperationErrors").IsEffectivelyShown());
            Assert.Equal((true, false), page.CloseButtonClasses);
        });
    }

    [Fact]
    internal async Task PartialResultListsTheErrorsWithoutTheUpdateRow()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.PartlySucceeded(MessageCode.ReasonFileInUse));
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the outcome is shown");
            using var page = new DialogOverPage(operation);

            Assert.Equal(ScriptedOperation.PartialTitle, page.Find<TextBlock>("OperationResultTitle").Text);
            Assert.Equal((false, true), page.ResultIcons);
            Assert.Contains(operation.ResultFiles, page.ShownTexts);
            Assert.DoesNotContain(page.Dialog.Descendants<PathIcon>(), icon => icon.Data == Icons.ArrowSync && icon.IsEffectivelyShown());
            Assert.Equal(
                [MessageLocalizer.Localize(new LocalizableMessage(MessageCode.ReasonFileInUse))],
                page.ItemTexts("OperationErrors")
            );
            Assert.False(page.Find<ItemsControl>("OperationResultWarnings").IsEffectivelyShown());
            Assert.Equal((false, true), page.CloseButtonClasses);
        });
    }

    [Fact]
    internal async Task LongListOfErrorsBuildsOnlyTheRowsInViewAndScrollsToTheLastOne()
    {
        const int Count = 3_000;

        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold();
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);
            await UiWait.CompletionAsync(step.Started, "the operation starts");

            step.Complete(
                ScriptedOperation.PartlySucceeded([.. Enumerable.Repeat(MessageCode.ReasonFileInUse, Count - 1), MessageCode.BackupInUse])
            );
            await UiWait.CompletionAsync(running, "the outcome is shown");
            var list = page.Find<ItemsControl>("OperationErrors");
            var scroll = list.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(scroll);
            await UiWait.UntilAsync(() => list.GetRealizedContainers().Any(), "the errors are listed");

            Assert.Equal(Count, list.ItemCount);
            var first = RowsInView(list, scroll);
            Assert.Equal(Enumerable.Range(0, first.Count), first);

            scroll.ScrollToEnd();
            await UiWait.UntilAsync(() => list.ContainerFromIndex(Count - 1) is not null, "the last error is reached");

            var last = RowsInView(list, scroll);
            Assert.Equal(Enumerable.Range(Count - last.Count, last.Count), last);
            var lastRow = list.ContainerFromIndex(Count - 1);
            Assert.NotNull(lastRow);
            Assert.Equal(
                MessageLocalizer.Localize(new LocalizableMessage(MessageCode.BackupInUse)),
                Assert.Single(lastRow.Descendants<TextBlock>()).Text
            );
            Assert.Equal(scroll.Viewport.Height, lastRow.TranslatePoint(new Point(0, lastRow.Bounds.Height), scroll)?.Y);
        });
    }

    [Fact]
    internal async Task ErrorsOutOfViewAreReachedWithTheKeyboard()
    {
        const int Count = 40;

        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold();
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);
            await UiWait.CompletionAsync(step.Started, "the operation starts");

            step.Complete(ScriptedOperation.PartlySucceeded([.. Enumerable.Repeat(MessageCode.ReasonFileInUse, Count)]));
            await UiWait.CompletionAsync(running, "the outcome is shown");
            var list = page.Find<ItemsControl>("OperationErrors");
            var scroll = list.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(scroll);
            await UiWait.UntilAsync(() => list.GetRealizedContainers().Any(), "the errors are listed");
            Assert.Null(list.ContainerFromIndex(Count - 1));

            Assert.True(scroll.Focus());

            for (var press = 0; press < Count && list.ContainerFromIndex(Count - 1) is null; press++)
            {
                var offset = scroll.Offset.Y;
                page.Host.Window.PressKey(Key.PageDown, PhysicalKey.PageDown);
                await UiWait.UntilAsync(() => scroll.Offset.Y > offset, "the list moves on by a page");
            }

            Assert.NotNull(list.ContainerFromIndex(Count - 1));
        });
    }

    [Fact]
    internal async Task FailedResultListsTheErrorsAndEnterClosesIt()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.Failed(MessageCode.InvalidPassword, MessageCode.BackupInUse));
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the outcome is shown");
            using var page = new DialogOverPage(operation);

            Assert.Equal(ScriptedOperation.FailureTitle, page.Find<TextBlock>("OperationResultTitle").Text);
            Assert.Equal(
                [
                    MessageLocalizer.Localize(new LocalizableMessage(MessageCode.InvalidPassword)),
                    MessageLocalizer.Localize(new LocalizableMessage(MessageCode.BackupInUse)),
                ],
                page.ItemTexts("OperationErrors")
            );
            Assert.False(page.Dialog.Descendants<Border>().Single(border => border.Classes.Contains("resultStats")).IsEffectivelyShown());

            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);

            Assert.Equal(OperationPhase.Idle, operation.Phase);
            Assert.Contains("closing", page.Dialog.Classes);
            await UiWait.CompletionAsync(page.Dialog.Completion, "the overlay finishes closing");
        });
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(40, 0)]
    [InlineData(40, 12)]
    internal async Task CloseButtonStaysInTheSmallestWindowHoweverMuchTheResultLists(int errors, int warnings)
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            ScriptedOperation script = new ScriptedOperation().Then(
                ScriptedOperation.PartlySucceeded(
                    Enumerable.Repeat(MessageCode.InvalidPassword, errors),
                    Enumerable.Repeat(MessageCode.FatFileSystemWarning, warnings)
                )
            );
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the outcome is shown");
            using var page = new DialogOverPage(operation, SmallestWindow);
            Button close = page.Find<Button>("OperationCloseButton");
            Border card = page.Dialog.Descendants<Border>().Single(static border => border.Name is "Card");
            await UiWait.UntilAsync(() => card.RenderTransform?.Value == Matrix.Identity, "the card settles in place");

            double top = close.TranslatePoint(default, page.Host.Window)!.Value.Y;
            double cardTop = card.TranslatePoint(default, page.Host.Window)!.Value.Y;

            Assert.InRange(cardTop, 24, SmallestWindow.Height);
            Assert.InRange(top + close.Bounds.Height, 0, cardTop + card.Bounds.Height - card.Padding.Bottom);
            Assert.InRange(cardTop + card.Bounds.Height, 0, SmallestWindow.Height - 24);
            Assert.Equal(warnings > 0, page.Find<ItemsControl>("OperationResultWarnings").IsEffectivelyShown());

            close.MouseClick();

            Assert.Equal(OperationPhase.Idle, operation.Phase);
            await UiWait.CompletionAsync(page.Dialog.Completion, "the overlay finishes closing");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal async Task PressingEnterTwiceOnTheResultDoesNotReachThePageUnderneath(bool closeButtonFocused)
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            ScriptedOperation script = new ScriptedOperation().Then(ScriptedOperation.Failed(MessageCode.InvalidPassword));
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the outcome is shown");
            using var page = new DialogOverPage(operation);

            if (closeButtonFocused)
            {
                Assert.True(page.Find<Button>("OperationCloseButton").Focus());
            }

            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);
            Assert.Contains("closing", page.Dialog.Classes);
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);

            Assert.Equal(0, page.PageButtonClicks);
            await UiWait.CompletionAsync(page.Dialog.Completion, "the overlay finishes closing");
        });
    }

    [Fact]
    internal async Task CloseButtonClosesTheResult()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation().Then(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(operation.RunAsync(script.Run()), "the outcome is shown");
            using var page = new DialogOverPage(operation);

            page.Find<Button>("OperationCloseButton").MouseClick();

            Assert.Equal(OperationPhase.Idle, operation.Phase);
            await UiWait.CompletionAsync(page.Dialog.Completion, "the overlay finishes closing");
        });
    }

    [Fact]
    internal async Task OverlayAnimatesInAndFocusesTheCardRatherThanAButton()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold();
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);

            Assert.Contains("open", page.Dialog.Classes);
            Assert.Equal("Card", (page.FocusedElement as Control)?.Name);

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");
            Assert.Equal("Card", (page.FocusedElement as Control)?.Name);
        });
    }

    [Fact]
    internal async Task PageUnderneathReceivesNoInputUntilTheOverlayIsRemoved()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold();
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);

            page.Host.Window.KeyTextInput("typed under the overlay");
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);
            page.PageButton.MouseClick();

            Assert.Equal(string.Empty, page.PageBox.Text ?? string.Empty);
            Assert.Equal(0, page.PageButtonClicks);
            Assert.Equal(OperationPhase.Running, operation.Phase);

            page.RemoveDialog();

            Assert.True(page.Dialog.Completion.IsCompleted);
            Assert.Same(page.PageBox, page.FocusedElement);
            page.Host.Window.KeyTextInput("typed");
            page.PageButton.MouseClick();
            Assert.Equal("typed", page.PageBox.Text);
            Assert.Equal(1, page.PageButtonClicks);

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is reached");
        });
    }

    [Fact]
    internal async Task WindowCannotBeClosedByTheUserWhileTheOperationRuns()
    {
        await session.RunAsync(async () =>
        {
            var operation = new OperationSession();
            var script = new ScriptedOperation();
            var step = script.ThenHold();
            var running = operation.RunAsync(script.Run());
            using var page = new DialogOverPage(operation);

            Assert.True(UserClose.IsRefused(page.Host.Window));

            step.Complete(ScriptedOperation.Succeeded());
            await UiWait.CompletionAsync(running, "the outcome is shown");

            Assert.False(UserClose.IsRefused(page.Host.Window));
        });
    }

    [Fact]
    internal async Task OverlayCoversTheWholeWindowWhileItsCardKeepsItsSize()
    {
        var (overlay, window, unbounded) = await session.RunAsync(() =>
        {
            using var page = new DialogOverPage(null);
            var covered = page.Dialog.Bounds.Size;

            page.Dialog.Measure(Size.Infinity);

            return (covered, page.Host.Window.ClientSize, page.Dialog.DesiredSize);
        });

        Assert.Equal(window, overlay);
        Assert.Equal(480 + (2 * 24), unbounded.Width);
        Assert.True(unbounded.Height < window.Height, $"The unbounded overlay is {unbounded.Height} high.");
    }

    [Fact]
    internal async Task OverlayWithoutAnOperationIgnoresTheKeys()
    {
        var (classes, focused) = await session.RunAsync(() =>
        {
            using var page = new DialogOverPage(null);

            page.Host.Window.PressKey(Key.Escape, PhysicalKey.Escape);
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);
            Assert.Equal(0, page.PageButtonClicks);

            return (page.Dialog.Classes.ToList(), page.FocusedElement as Control);
        });

        Assert.Contains("open", classes);
        Assert.DoesNotContain("closing", classes);
        Assert.Equal("Card", focused?.Name);
    }

    private static List<int> RowsInView(ItemsControl list, ScrollViewer scroll)
    {
        var rows = list.GetRealizedContainers().ToList();

        Assert.NotEmpty(rows);
        Assert.All(
            rows,
            row =>
            {
                var top = row.TranslatePoint(default, scroll)?.Y;
                Assert.True(top < scroll.Viewport.Height && top + row.Bounds.Height > 0, $"A row at {top} is out of view.");
            }
        );

        return [.. rows.Select(list.IndexFromContainer).Order()];
    }

    /// <summary>
    /// The operation overlay shown over a page with a text box and a default button whose clicks it counts, with the
    /// parts of the overlay the tests act on and read.
    /// </summary>
    private sealed class DialogOverPage : IDisposable
    {
        private readonly OverlayLayer layer;

        public DialogOverPage(OperationSession? operation, Size? windowSize = null)
        {
            Size size = windowSize ?? new Size(900, 700);
            this.PageButton.Click += (_, _) => this.PageButtonClicks++;
            this.Host = TestWindow.Show(new StackPanel { Children = { this.PageBox, this.PageButton } }, size.Width, size.Height);
            _ = this.PageBox.Focus();

            this.layer = OverlayLayer.GetOverlayLayer(this.Host.Window) ?? throw new InvalidOperationException("The window has no overlay layer.");
            this.Dialog = new OperationDialog { DataContext = operation };
            this.layer.Children.Add(this.Dialog);
            Dispatcher.UIThread.RunJobs();
        }

        public TestWindow Host { get; }

        public TextBox PageBox { get; } = new();

        public Button PageButton { get; } = new() { Content = "Start", IsDefault = true, Width = 120, Height = 40 };

        public int PageButtonClicks { get; private set; }

        public OperationDialog Dialog { get; }

        public IInputElement? FocusedElement => this.Host.Window.FocusManager?.GetFocusedElement();

        public (bool Running, bool Warnings, bool Result) VisiblePanels =>
            (this.Panel("RunningPanel"), this.Panel("WarningsPanel"), this.Panel("ResultPanel"));

        public List<string> ShownTexts =>
            [.. this.Dialog.Descendants<TextBlock>().Where(text => text.IsEffectivelyShown()).Select(text => text.Text ?? string.Empty)];

        public (int Lit, int Total) Segments
        {
            get
            {
                var segments = this.Dialog.Descendants<Border>()
                    .Where(border => border.Classes.Contains("chunk") && border.IsEffectivelyShown())
                    .ToList();
                return (segments.Count(segment => segment.Classes.Contains("lit")), segments.Count);
            }
        }

        public (bool Success, bool Error) ResultIcons =>
            (
                this.Dialog.Descendants<PathIcon>().Single(icon => icon.Data == Icons.CheckCircle).IsEffectivelyShown(),
                this.Dialog.Descendants<PathIcon>().Single(icon => icon.Data == Icons.ErrorCircle).IsEffectivelyShown()
            );

        public (bool Primary, bool Secondary) CloseButtonClasses
        {
            get
            {
                var close = this.Find<Button>("OperationCloseButton");
                return (close.Classes.Contains("primary"), close.Classes.Contains("secondary"));
            }
        }

        public T Find<T>(string automationId)
            where T : Control
        {
            return this.Dialog.ByAutomationId<T>(automationId);
        }

        public List<string> ItemTexts(string automationId)
        {
            var list = this.Find<ItemsControl>(automationId);
            Assert.True(list.IsEffectivelyShown(), $"The list '{automationId}' is not shown.");
            return [.. list.Descendants<TextBlock>().Select(text => text.Text ?? string.Empty)];
        }

        public void RemoveDialog()
        {
            _ = this.layer.Children.Remove(this.Dialog);
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            this.RemoveDialog();
            this.Host.Dispose();
        }

        private bool Panel(string name)
        {
            Panel? panel = this.Dialog.FindControl<Panel>(name);
            Assert.NotNull(panel);
            return panel.IsVisible;
        }
    }
}
