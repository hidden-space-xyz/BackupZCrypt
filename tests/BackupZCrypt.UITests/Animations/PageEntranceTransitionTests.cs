using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;

using BackupZCrypt.Desktop.Animations;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Animations;

/// <summary>
/// Tests the page transition: the outgoing page disappears at once, the incoming one is first painted transparent
/// and lowered, then fades and rises into place from the next dispatcher frame, and a superseded transition stops
/// waiting without leaving a half-started motion behind.
/// </summary>
/// <param name="session">The headless session the pages are shown in.</param>
public sealed class PageEntranceTransitionTests(HeadlessSession session)
{
    [Fact]
    internal async Task StartHidesTheOutgoingPageAtOnceAndHoldsTheIncomingOneTransparentAndLowered()
    {
        await session.RunAsync(async () =>
        {
            var from = new Border();
            var to = new Border { IsVisible = false };
            using var host = TestWindow.Show(new Panel { Children = { from, to } }, 300, 200);
            var transition = new PageEntranceTransition { Offset = 30, Duration = TimeSpan.FromMilliseconds(30) };

            var entrance = transition.Start(from, to, forward: true, CancellationToken.None);

            Assert.False(from.IsVisible);
            Assert.True(to.IsVisible);
            Assert.Equal(0, to.Opacity);
            Assert.Equal(Matrix.CreateTranslation(0, 30), to.RenderTransform?.Value);
            Assert.Null(to.Transitions);
            Assert.False(entrance.IsCompleted);

            await UiWait.CompletionAsync(entrance, "the entrance ends");
        });
    }

    [Fact]
    internal async Task IncomingPageFadesAndRisesIntoPlaceOnTheNextFrame()
    {
        await session.RunAsync(async () =>
        {
            var to = new Border();
            using var host = TestWindow.Show(new Panel { Children = { to } }, 300, 200);
            var transition = new PageEntranceTransition
            {
                Duration = TimeSpan.FromMilliseconds(40),
                FadeDuration = TimeSpan.FromMilliseconds(25),
            };

            var entrance = transition.Start(null, to, forward: false, CancellationToken.None);
            Dispatcher.UIThread.RunJobs();

            Assert.NotNull(to.Transitions);
            Assert.Collection(
                to.Transitions,
                fade =>
                {
                    var opacity = Assert.IsType<DoubleTransition>(fade);
                    Assert.Equal(Visual.OpacityProperty, opacity.Property);
                    Assert.Equal(TimeSpan.FromMilliseconds(25), opacity.Duration);
                },
                rise =>
                {
                    var transform = Assert.IsType<TransformOperationsTransition>(rise);
                    Assert.Equal(Visual.RenderTransformProperty, transform.Property);
                    Assert.Equal(TimeSpan.FromMilliseconds(40), transform.Duration);
                }
            );

            await UiWait.CompletionAsync(entrance, "the entrance ends");
            await UiWait.UntilAsync(
                () => to.Opacity == 1 && to.RenderTransform?.Value == Matrix.Identity,
                "the page rests opaque and in place"
            );
        });
    }

    [Fact]
    internal async Task TransitionSupersededBeforeTheRiseEndsWithoutStartingIt()
    {
        await session.RunAsync(async () =>
        {
            var to = new Border();
            using var host = TestWindow.Show(new Panel { Children = { to } }, 300, 200);
            using var navigation = new CancellationTokenSource();
            var transition = new PageEntranceTransition { Duration = TimeSpan.FromHours(1) };

            var entrance = transition.Start(null, to, forward: true, navigation.Token);
            await navigation.CancelAsync();

            await UiWait.CompletionAsync(entrance, "the superseded entrance stops waiting");
            Assert.Null(to.Transitions);
            Assert.Equal(0, to.Opacity);
        });
    }

    [Fact]
    internal async Task TransitionSupersededDuringTheRiseStopsWaitingAndLetsThePageSettle()
    {
        await session.RunAsync(async () =>
        {
            var to = new Border();
            using var host = TestWindow.Show(new Panel { Children = { to } }, 300, 200);
            using var navigation = new CancellationTokenSource();
            var transition = new PageEntranceTransition
            {
                Duration = TimeSpan.FromHours(1),
                FadeDuration = TimeSpan.FromMilliseconds(10),
            };

            var entrance = transition.Start(null, to, forward: true, navigation.Token);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(to.Transitions);
            await navigation.CancelAsync();

            await UiWait.CompletionAsync(entrance, "the superseded entrance stops waiting");
            await UiWait.UntilAsync(() => to.Opacity == 1, "the page becomes opaque");
        });
    }

    [Fact]
    internal async Task AlreadySupersededTransitionOnlyHidesTheOutgoingPage()
    {
        await session.RunAsync(() =>
        {
            var from = new Border();
            var to = new Border { IsVisible = false, Opacity = 0.5 };
            using var host = TestWindow.Show(new Panel { Children = { from, to } }, 300, 200);
            using var navigation = new CancellationTokenSource();
            navigation.Cancel();

            var entrance = new PageEntranceTransition().Start(from, to, forward: true, navigation.Token);

            Assert.True(entrance.IsCompletedSuccessfully);
            Assert.False(from.IsVisible);
            Assert.False(to.IsVisible);
            Assert.Equal(0.5, to.Opacity);
            Assert.Null(to.RenderTransform);
        });
    }

    [Fact]
    internal async Task TransitionWithoutAnIncomingPageOnlyHidesTheOutgoingOne()
    {
        await session.RunAsync(() =>
        {
            var from = new Border();
            using var host = TestWindow.Show(new Panel { Children = { from } }, 300, 200);

            var entrance = new PageEntranceTransition().Start(from, null, forward: true, CancellationToken.None);

            Assert.True(entrance.IsCompletedSuccessfully);
            Assert.False(from.IsVisible);
        });
    }
}
