using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;

using BackupZCrypt.Desktop.Behaviors;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Behaviors;

/// <summary>
/// Tests the scope that keeps keyboard input inside an in-window overlay: the page underneath can neither be typed
/// into nor react to its shortcuts and default button while the scope is open, and gets its focus back afterwards.
/// </summary>
/// <param name="session">The headless session the page and overlay are shown in.</param>
public sealed class ModalInputScopeTests(HeadlessSession session)
{
    [Fact]
    internal async Task OpenGivesNoScopeForAnOverlayOutsideAWindow()
    {
        var scope = await session.RunAsync(() => ModalInputScope.Open(new Border(), () => { }));

        Assert.Null(scope);
    }

    [Fact]
    internal async Task KeyPressAimedAtThePageIsSwallowedAndFocusMovesIntoTheOverlay()
    {
        var (clicksBefore, clicksDuring, refocused, focused) = await session.RunAsync(() =>
        {
            using var page = new PageWithOverlay();
            page.PageBox.TypeText("x");
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);
            var before = page.DefaultClicks;
            var refocusCount = 0;

            using var scope = ModalInputScope.Open(page.Overlay, () =>
            {
                refocusCount++;
                _ = page.OverlayBox.Focus();
            });
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);

            return (before, page.DefaultClicks - before, refocusCount, page.FocusedElement);
        });

        Assert.Equal(1, clicksBefore);
        Assert.Equal(0, clicksDuring);
        Assert.Equal(1, refocused);
        Assert.Equal(PageWithOverlay.OverlayBoxName, (focused as Control)?.Name);
    }

    [Fact]
    internal async Task TextTypedIntoThePageIsSwallowed()
    {
        var pageText = await session.RunAsync(() =>
        {
            using var page = new PageWithOverlay();
            page.PageBox.TypeText("kept ");

            using var scope = ModalInputScope.Open(page.Overlay, () => { });
            page.PageBox.TypeText("swallowed");

            return page.PageBox.Text;
        });

        Assert.Equal("kept ", pageText);
    }

    [Fact]
    internal async Task InputInsideTheOverlayGoesThrough()
    {
        var (overlayText, refocused) = await session.RunAsync(() =>
        {
            using var page = new PageWithOverlay();
            var refocusCount = 0;
            using var scope = ModalInputScope.Open(page.Overlay, () => refocusCount++);

            page.OverlayBox.TypeText("abc");
            page.Host.Window.PressKey(Key.Back, PhysicalKey.Backspace);

            return (page.OverlayBox.Text, refocusCount);
        });

        Assert.Equal("ab", overlayText);
        Assert.Equal(0, refocused);
    }

    [Fact]
    internal async Task DisposeStopsInterceptingAndHandsFocusBackToThePage()
    {
        var (focused, pageText, clicks) = await session.RunAsync(() =>
        {
            using var page = new PageWithOverlay();
            _ = page.PageBox.Focus();
            var scope = ModalInputScope.Open(page.Overlay, () => page.OverlayBox.Focus());
            Assert.NotNull(scope);
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);

            scope.Dispose();
            var focusedAfterDispose = page.FocusedElement;
            page.Host.Window.KeyTextInput("typed");
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);

            return (focusedAfterDispose, page.PageBox.Text, page.DefaultClicks);
        });

        Assert.Equal(PageWithOverlay.PageBoxName, (focused as Control)?.Name);
        Assert.Equal("typed", pageText);
        Assert.Equal(1, clicks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task DisposeLeavesFocusWhereItIsWhenThePageElementCannotTakeItBack(bool removeFromWindow)
    {
        var focused = await session.RunAsync(() =>
        {
            using var page = new PageWithOverlay();
            _ = page.PageBox.Focus();
            var scope = ModalInputScope.Open(page.Overlay, () => page.OverlayBox.Focus());
            Assert.NotNull(scope);
            page.Host.Window.PressKey(Key.Enter, PhysicalKey.Enter);

            if (removeFromWindow)
            {
                _ = page.PagePanel.Children.Remove(page.PageBox);
            }
            else
            {
                page.PageBox.Focusable = false;
            }

            scope.Dispose();
            return page.FocusedElement;
        });

        Assert.Equal(PageWithOverlay.OverlayBoxName, (focused as Control)?.Name);
    }

    [Fact]
    internal async Task KeyPressOnTheFocusedOverlayItselfGoesThrough()
    {
        var (refocused, keyReachedOverlay) = await session.RunAsync(() =>
        {
            using var page = new PageWithOverlay();
            page.Overlay.Focusable = true;
            var overlayKeys = 0;
            page.Overlay.KeyDown += (_, _) => overlayKeys++;
            Assert.True(page.Overlay.Focus());
            var refocusCount = 0;
            using var scope = ModalInputScope.Open(page.Overlay, () => refocusCount++);

            page.Host.Window.PressKey(Key.Escape, PhysicalKey.Escape);

            return (refocusCount, overlayKeys);
        });

        Assert.Equal(0, refocused);
        Assert.Equal(1, keyReachedOverlay);
    }

    [Fact]
    internal async Task ScopeOpenedWithNothingFocusedLeavesFocusInTheOverlayWhenDisposed()
    {
        var focused = await session.RunAsync(() =>
        {
            using var page = new PageWithOverlay();
            _ = page.Host.Window.FocusManager?.Focus(null);
            Assert.Null(page.FocusedElement);
            var scope = ModalInputScope.Open(page.Overlay, () => page.OverlayBox.Focus());
            Assert.NotNull(scope);
            page.Host.Window.PressKey(Key.Tab, PhysicalKey.Tab);

            scope.Dispose();
            return page.FocusedElement;
        });

        Assert.Equal(PageWithOverlay.OverlayBoxName, (focused as Control)?.Name);
    }

    /// <summary>
    /// A window that shows a page, with a text box and a default button whose clicks it counts, and an overlay with
    /// a text box of its own.
    /// </summary>
    private sealed class PageWithOverlay : IDisposable
    {
        public const string PageBoxName = "PageBox";

        public const string OverlayBoxName = "OverlayBox";

        public PageWithOverlay()
        {
            this.DefaultButton.Click += (_, _) => this.DefaultClicks++;
            this.PagePanel = new StackPanel { Children = { this.PageBox, this.DefaultButton } };
            this.Overlay = new Border { Child = this.OverlayBox };
            this.Host = TestWindow.Show(new StackPanel { Children = { this.PagePanel, this.Overlay } }, 400, 300);
        }

        public TextBox PageBox { get; } = new() { Name = PageBoxName };

        public Button DefaultButton { get; } = new() { Content = "Start", IsDefault = true };

        public StackPanel PagePanel { get; }

        public Border Overlay { get; }

        public TextBox OverlayBox { get; } = new() { Name = OverlayBoxName };

        public TestWindow Host { get; }

        public int DefaultClicks { get; private set; }

        public IInputElement? FocusedElement => this.Host.Window.FocusManager?.GetFocusedElement();

        public void Dispose()
        {
            this.Host.Dispose();
        }
    }
}
