using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;

using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.UITests.Headless;

namespace BackupZCrypt.UITests.Controls;

/// <summary>
/// Tests the password box: it is drawn as a text box, takes no more characters than a backup password may have,
/// and never hands the typed text to an accessibility client while it is masked.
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

    private static IValueProvider ValueProviderOf(PasswordTextBox box)
    {
        return Assert.IsType<IValueProvider>(ControlAutomationPeer.CreatePeerForElement(box), exactMatch: false);
    }
}
