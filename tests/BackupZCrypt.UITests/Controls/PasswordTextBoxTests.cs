using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;

using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.TestUtilities.Desktop;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Controls;

/// <summary>
/// Tests the password box: it is drawn as a text box, takes no more characters than a backup password may have,
/// never hands the typed text to an accessibility client while it is masked, and lets the revealed text reach a
/// clipboard only as a secret.
/// </summary>
/// <param name="session">The headless session the box is shown in.</param>
public sealed class PasswordTextBoxTests(HeadlessSession session)
{
    [Fact]
    internal async Task BoxIsDrawnWithTheTextBoxTemplate()
    {
        var presenters = await session.RunAsync(() =>
        {
            var box = new PasswordTextBox { PasswordChar = '●' };
            using var host = TestWindow.Show(box, 400, 200);

            return box.Descendants<TextPresenter>().Count;
        });

        Assert.Equal(1, presenters);
    }

    [Fact]
    internal async Task TypingStopsAtTheLongestAcceptedPassword()
    {
        var text = await session.RunAsync(() =>
        {
            var box = new PasswordTextBox { PasswordChar = '●' };
            using var host = TestWindow.Show(box, 400, 200);

            box.TypeText(new string('k', PasswordConstants.MaxLength + 44));

            return box.Text;
        });

        Assert.Equal(new string('k', PasswordConstants.MaxLength), text);
    }

    [Fact]
    internal async Task PastingStopsAtTheLongestAcceptedPassword()
    {
        var text = await session.RunAsync(async () =>
        {
            var box = new PasswordTextBox { PasswordChar = '●' };
            using var host = TestWindow.Show(box, 400, 200);
            await host.Window.Clipboard!.SetTextAsync(new string('p', PasswordConstants.MaxLength + 10));

            Assert.True(box.Focus());
            host.Window.PressKey(Key.V, PhysicalKey.V, RawInputModifiers.Control);
            await UiWait.UntilAsync(() => !string.IsNullOrEmpty(box.Text), "the pasted text arrives");

            return box.Text;
        });

        Assert.Equal(new string('p', PasswordConstants.MaxLength), text);
    }

    [Theory]
    [InlineData('●', false, "s3cret!", "●●●●●●●")]
    [InlineData('*', false, "s3cret!", "*******")]
    [InlineData('●', true, "s3cret!", "s3cret!")]
    [InlineData('\0', false, "s3cret!", "s3cret!")]
    [InlineData('●', false, null, "")]
    internal async Task AccessibilityValueCarriesTheTextOnlyWhileItIsShown(
        char passwordChar,
        bool revealed,
        string? text,
        string expected
    )
    {
        var value = await session.RunAsync(() =>
        {
            var box = new PasswordTextBox { PasswordChar = passwordChar, RevealPassword = revealed, Text = text };
            using var host = TestWindow.Show(box, 400, 200);

            return ValueProviderOf(box).Value;
        });

        Assert.Equal(expected, value);
    }

    [Fact]
    internal async Task AccessibilityValueFollowsTheRevealToggle()
    {
        var values = await session.RunAsync(() =>
        {
            var box = new PasswordTextBox { PasswordChar = '●', Text = "abc" };
            using var host = TestWindow.Show(box, 400, 200);
            var provider = ValueProviderOf(box);

            var masked = provider.Value;
            box.RevealPassword = true;
            var revealed = provider.Value;
            box.RevealPassword = false;

            return (masked, revealed, provider.Value);
        });

        Assert.Equal(("●●●", "abc", "●●●"), values);
    }

    [Fact]
    internal async Task AccessibilityClientCannotEnterMoreThanTheLongestAcceptedPassword()
    {
        var (capped, shortText, cleared, uncapped) = await session.RunAsync(() =>
        {
            var box = new PasswordTextBox { PasswordChar = '●' };
            using var host = TestWindow.Show(box, 400, 200);
            var provider = ValueProviderOf(box);

            provider.SetValue(new string('a', PasswordConstants.MaxLength + 1));
            var capped = box.Text;
            provider.SetValue("short");
            var shortText = box.Text;
            provider.SetValue(null);
            var cleared = box.Text;
            box.MaxLength = 0;
            provider.SetValue(new string('b', PasswordConstants.MaxLength + 1));

            return (capped, shortText, cleared, box.Text);
        });

        Assert.Equal(new string('a', PasswordConstants.MaxLength), capped);
        Assert.Equal("short", shortText);
        Assert.True(string.IsNullOrEmpty(cleared));
        Assert.Equal(new string('b', PasswordConstants.MaxLength + 1), uncapped);
    }

    [Fact]
    internal async Task AccessibilityPeerDescribesAnEditControlWithItsPlaceholderAndReadOnlyState()
    {
        var description = await session.RunAsync(() =>
        {
            var box = new PasswordTextBox { PasswordChar = '●', PlaceholderText = "Enter the password" };
            using var host = TestWindow.Show(box, 400, 200);
            var peer = ControlAutomationPeer.CreatePeerForElement(box);
            var provider = Assert.IsType<IValueProvider>(peer, exactMatch: false);

            var editable = provider.IsReadOnly;
            box.IsReadOnly = true;

            return (peer.GetAutomationControlType(), peer.GetPlaceholderText(), editable, provider.IsReadOnly);
        });

        Assert.Equal((AutomationControlType.Edit, "Enter the password", false, true), description);
    }

    [Theory]
    [InlineData('\0')]
    [InlineData('●')]
    internal async Task RevealedTextIsCopiedAndCutOnlyAsASecret(char passwordChar)
    {
        await session.RunAsync(async () =>
        {
            var clipboard = new FakeClipboardService();
            var box = new PasswordTextBox { PasswordChar = passwordChar, RevealPassword = true, Text = "s3cret!" };
            using var host = TestWindow.Show(box, 400, 200);
            PasswordTextBox.SetSecretCopier(host.Window, clipboard.SetSensitiveTextAsync);
            await host.Window.Clipboard!.SetTextAsync("sentinel");
            Assert.True(box.Focus());
            (box.SelectionStart, box.SelectionEnd) = (0, 6);

            host.Window.PressKey(Key.C, PhysicalKey.C, RawInputModifiers.Control);
            Assert.Equal(["s3cret"], clipboard.Writes);
            Assert.Equal("s3cret!", box.Text);

            host.Window.PressKey(Key.X, PhysicalKey.X, RawInputModifiers.Control);
            Assert.Equal(["s3cret", "s3cret"], clipboard.Writes);
            Assert.Equal("!", box.Text);
            Assert.Equal("sentinel", await host.Window.Clipboard!.TryGetTextAsync());
        });
    }

    [Fact]
    internal async Task CutKeepsTheTextThatCouldNotBeCopied()
    {
        await session.RunAsync(() =>
        {
            var clipboard = new FakeClipboardService { IsBusy = true };
            var box = new PasswordTextBox { Text = "s3cret!" };
            using var host = TestWindow.Show(box, 400, 200);
            PasswordTextBox.SetSecretCopier(host.Window, clipboard.SetSensitiveTextAsync);

            box.SelectAll();
            box.Cut();

            Assert.Empty(clipboard.Writes);
            Assert.Equal("s3cret!", box.Text);
        });
    }

    [Theory]
    [InlineData(0, 7, "")]
    [InlineData(0, 3, "s3cret!")]
    internal async Task CutDeletesTheCopiedTextOnlyWhileItIsStillSelected(int start, int end, string expected)
    {
        await session.RunAsync(async () =>
        {
            var copy = new TaskCompletionSource<bool>();
            var box = new PasswordTextBox { Text = "s3cret!" };
            using var host = TestWindow.Show(box, 400, 200);
            PasswordTextBox.SetSecretCopier(host.Window, _ => copy.Task);

            box.SelectAll();
            box.Cut();
            Assert.Equal("s3cret!", box.Text);
            (box.SelectionStart, box.SelectionEnd) = (start, end);
            copy.SetResult(true);
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);

            Assert.Equal(expected, box.Text ?? string.Empty);
        });
    }

    [Fact]
    internal async Task NothingIsCopiedOrCutWithoutASecretCopier()
    {
        await session.RunAsync(async () =>
        {
            var box = new PasswordTextBox { Text = "s3cret!" };
            using var host = TestWindow.Show(box, 400, 200);
            await host.Window.Clipboard!.SetTextAsync("sentinel");

            box.SelectAll();
            box.Copy();
            box.Cut();

            Assert.Equal("sentinel", await host.Window.Clipboard!.TryGetTextAsync());
            Assert.Equal("s3cret!", box.Text);
        });
    }

    [Theory]
    [InlineData('\0', "drag")]
    [InlineData('●', "drag")]
    [InlineData('●', "double click")]
    [InlineData('●', "double tap")]
    internal async Task SelectingRevealedTextDoesNotPublishItToThePrimarySelection(char passwordChar, string gesture)
    {
        await session.RunAsync(async () =>
        {
            var password = new PasswordTextBox { PasswordChar = passwordChar, RevealPassword = true };

            Assert.Equal(("secret", "secret"), await SelectWithPrimarySelectionAsync(new TextBox(), gesture));
            Assert.Equal(("secret", "sentinel"), await SelectWithPrimarySelectionAsync(password, gesture));
        });
    }

    [Fact]
    internal async Task TappingPlacesTheCaretWhereATextBoxDoes()
    {
        var (stock, password) = await session.RunAsync(() => (CaretAfterTapping(new TextBox()), CaretAfterTapping(new PasswordTextBox())));

        Assert.InRange(stock, 1, 5);
        Assert.Equal(stock, password);
    }

    private static async Task<(string Selected, string? Published)> SelectWithPrimarySelectionAsync(TextBox box, string gesture)
    {
        box.Text = "secret";
        using var host = TestWindow.Show(box, 400, 200);
        PrimarySelection.OfferTo(host.Window);
        await host.Window.Clipboard!.SetTextAsync("sentinel");
        var (start, middle, end) = TextPointsOf(box, host.Window);

        switch (gesture)
        {
            case "drag":
                host.Window.MouseDown(start, MouseButton.Left);
                host.Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                host.Window.MouseUp(end, MouseButton.Left);
                break;
            case "double click":
                host.Window.MouseClickAt(middle);
                host.Window.MouseClickAt(middle);
                break;
            default:
                host.Window.TouchEnd(host.Window.TouchBegin(middle), middle);
                host.Window.TouchEnd(host.Window.TouchBegin(middle), middle);
                break;
        }

        Dispatcher.UIThread.RunJobs();
        return (box.SelectedText, await host.Window.Clipboard!.TryGetTextAsync());
    }

    private static int CaretAfterTapping(TextBox box)
    {
        box.Text = "secret";
        using var host = TestWindow.Show(box, 400, 200);
        var (_, middle, _) = TextPointsOf(box, host.Window);

        host.Window.TouchEnd(host.Window.TouchBegin(middle), middle);
        Dispatcher.UIThread.RunJobs();

        return box.CaretIndex;
    }

    private static (Point Start, Point Middle, Point End) TextPointsOf(TextBox box, Window window)
    {
        var presenter = box.Descendants<TextPresenter>().Single();
        var line = presenter.TextLayout.TextLines[0];
        var origin = presenter.TranslatePoint(new Point(0, line.Height / 2), window);
        Assert.NotNull(origin);

        return (
            origin.Value,
            origin.Value + new Point(line.WidthIncludingTrailingWhitespace / 2, 0),
            origin.Value + new Point(line.WidthIncludingTrailingWhitespace, 0)
        );
    }

    private static IValueProvider ValueProviderOf(PasswordTextBox box)
    {
        return Assert.IsType<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(box), exactMatch: false);
    }
}
