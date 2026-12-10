using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Threading;

using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Desktop.Controls;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Desktop.Controls;

/// <summary>
/// UI tests for <see cref="PasswordTextBox"/>: accessibility clients must never read a masked password, only
/// the mask, while the box still behaves as an editable text field for them, and no input, typed, pasted, or
/// set by such a client, makes the password longer than <see cref="PasswordConstants.MaxLength"/>.
/// </summary>
public sealed class PasswordTextBoxTests
{
    [Fact]
    internal Task AutomationValue_WhileMasked_IsOneMaskCharacterPerTypedCharacter()
    {
        return WithPeerAsync(
            () => new PasswordTextBox { PasswordChar = '*', Text = "secret" },
            static (_, value, _) => Assert.Equal("******", value.Value)
        );
    }

    [Fact]
    internal Task AutomationValue_WhileMaskedAndEmpty_IsEmpty()
    {
        return WithPeerAsync(
            () => new PasswordTextBox { PasswordChar = '*' },
            static (_, value, _) => Assert.Equal(string.Empty, value.Value)
        );
    }

    [Theory]
    [InlineData('*', true)]
    [InlineData('\0', false)]
    internal Task AutomationValue_WhenRevealedOrUnmasked_IsTheText(char passwordChar, bool reveal)
    {
        return WithPeerAsync(
            () => new PasswordTextBox { PasswordChar = passwordChar, RevealPassword = reveal, Text = "secret" },
            static (_, value, _) => Assert.Equal("secret", value.Value)
        );
    }

    [Fact]
    internal Task AutomationPeer_DescribesAnEditableFieldWithItsPlaceholder()
    {
        return WithPeerAsync(
            () => new PasswordTextBox { PasswordChar = '*', PlaceholderText = "Password", IsReadOnly = true },
            static (box, value, peer) =>
            {
                value.SetValue("typed");

                Assert.Multiple(
                    () => Assert.Equal("typed", box.Text),
                    () => Assert.True(value.IsReadOnly),
                    () => Assert.Equal(AutomationControlType.Edit, peer.GetAutomationControlType()),
                    () => Assert.Equal("Password", peer.GetPlaceholderText())
                );
            }
        );
    }

    [Fact]
    internal Task Typing_AtTheLongestAcceptedPassword_AddsNoCharacter()
    {
        return WithShownBoxAsync(static (window, box) =>
        {
            var full = new string('a', PasswordConstants.MaxLength);
            box.Text = full;
            box.CaretIndex = full.Length;

            window.KeyTextInput("b");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(full, box.Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    internal Task Pasting_MoreThanTheLongestAcceptedPassword_KeepsOnlyItsStart()
    {
        return WithShownBoxAsync(static async (window, box) =>
        {
            var pasted = string.Concat(Enumerable.Repeat("0123456789", 30));
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync(pasted);

            try
            {
                box.Paste();
                await HeadlessUi.WaitUntilAsync(() => !string.IsNullOrEmpty(box.Text));

                Assert.Equal(pasted[..PasswordConstants.MaxLength], box.Text);
            }
            finally
            {
                await clipboard.ClearAsync();
            }
        });
    }

    [Fact]
    internal Task AutomationSetValue_LongerThanTheLongestAcceptedPassword_KeepsOnlyItsStart()
    {
        var tooLong = new string('a', PasswordConstants.MaxLength) + "overflow";

        return WithPeerAsync(
            () => new PasswordTextBox { PasswordChar = '*' },
            (box, value, _) =>
            {
                value.SetValue(tooLong);

                Assert.Equal(tooLong[..PasswordConstants.MaxLength], box.Text);
            }
        );
    }

    [Theory]
    [InlineData(PasswordConstants.MaxLength, null)]
    [InlineData(0, "overflow")]
    internal Task AutomationSetValue_WithinTheCapOrWithoutOne_KeepsTheValueWhole(int maxLength, string? suffix)
    {
        var value = suffix is null ? null : new string('a', PasswordConstants.MaxLength) + suffix;

        return WithPeerAsync(
            () => new PasswordTextBox { PasswordChar = '*', MaxLength = maxLength, Text = "previous" },
            (box, provider, _) =>
            {
                provider.SetValue(value);

                Assert.Equal(value, box.Text);
            }
        );
    }

    /// <summary>
    /// Shows a focused, masked password box in a window and runs the test body against them.
    /// </summary>
    /// <param name="test">The test body, given the window and the box.</param>
    /// <returns>A task that completes once the test has run on the UI thread.</returns>
    private static Task WithShownBoxAsync(Func<Window, PasswordTextBox, Task> test)
    {
        return HeadlessUi.RunAsync(async () =>
        {
            PasswordTextBox box = new() { PasswordChar = '*' };
            var window = HeadlessUi.Show(box);

            try
            {
                box.Focus();
                Dispatcher.UIThread.RunJobs();
                await test(window, box);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// Shows a password box and hands its automation peer to the assertions.
    /// </summary>
    /// <param name="createBox">Creates the box to show, on the UI thread.</param>
    /// <param name="assert">The assertions over the box, its value provider, and its peer.</param>
    /// <returns>A task that completes once the test has run on the UI thread.</returns>
    private static Task WithPeerAsync(
        Func<PasswordTextBox> createBox,
        Action<PasswordTextBox, IValueProvider, AutomationPeer> assert
    )
    {
        return HeadlessUi.RunAsync(() =>
        {
            var box = createBox();
            var window = HeadlessUi.Show(box);

            try
            {
                var peer = ControlAutomationPeer.CreatePeerForElement(box);
                assert(box, Assert.IsType<IValueProvider>(peer, exactMatch: false), peer);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
