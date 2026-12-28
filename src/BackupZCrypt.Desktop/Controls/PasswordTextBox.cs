using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

using BackupZCrypt.Application.Passwords;

namespace BackupZCrypt.Desktop.Controls;

/// <summary>
/// A text box for passwords whose accessibility value never carries the typed text while it is masked,
/// which copies the revealed text only as a secret, and which takes no more characters than a backup
/// password may have.
/// </summary>
/// <remarks>
/// <para>
/// The stock text box publishes its text through UI Automation even when a password character hides
/// it on screen, so any accessibility client — a screen reader reading it aloud, or another program
/// polling it — could read the password. This control reports the masked characters instead, and
/// only exposes the text while the user has chosen to reveal it.
/// </para>
/// <para>
/// The box stops accepting input at <see cref="PasswordConstants.MaxLength"/> characters, whether they
/// are typed, pasted, or set by an accessibility client, so the user can never enter a password the
/// request validator would refuse for its length.
/// </para>
/// <para>
/// While the text is revealed, the stock text box copies and cuts it as ordinary text, which stays on the
/// clipboard and in its history. This control hands it to the copier set in
/// <see cref="SecretCopierProperty"/> instead, and copies nothing when there is none.
/// </para>
/// </remarks>
internal sealed class PasswordTextBox : TextBox
{
    /// <summary>
    /// Defines the attached property holding the function that copies a secret to the clipboard and reports
    /// whether it could. Every password box below the element it is set on inherits it.
    /// </summary>
    public static readonly AttachedProperty<Func<string, Task<bool>>?> SecretCopierProperty =
        AvaloniaProperty.RegisterAttached<PasswordTextBox, Control, Func<string, Task<bool>>?>(
            "SecretCopier",
            inherits: true
        );

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordTextBox"/> class, capped at the longest
    /// accepted password.
    /// </summary>
    public PasswordTextBox()
    {
        this.MaxLength = PasswordConstants.MaxLength;
        this.CopyingToClipboard += this.OnCopyingToClipboard;
        this.CuttingToClipboard += this.OnCuttingToClipboard;
    }

    /// <summary>
    /// Gets the type whose styles and template the control uses: those of a regular text box.
    /// </summary>
    protected override Type StyleKeyOverride => typeof(TextBox);

    /// <summary>
    /// Gets a value indicating whether the text is currently hidden behind the password character.
    /// </summary>
    private bool IsMasked => this.PasswordChar != default && !this.RevealPassword;

    /// <summary>
    /// Sets the function the password boxes in an element copy their text with.
    /// </summary>
    /// <param name="element">The element holding the password boxes.</param>
    /// <param name="copier">
    /// Copies a secret to the clipboard and reports whether it could, or <see langword="null"/> to copy nothing.
    /// </param>
    public static void SetSecretCopier(Control element, Func<string, Task<bool>>? copier)
    {
        ArgumentNullException.ThrowIfNull(element);

        _ = element.SetValue(SecretCopierProperty, copier);
    }

    /// <inheritdoc/>
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        return new PasswordTextBoxAutomationPeer(this);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// On X11 the stock text box also publishes the text just selected with the left button, a finger, or a pen
    /// to the primary selection, which any program can read and nothing clears. It does so only for a release of
    /// the left button and does nothing else with that button, so it is told of the release without the button:
    /// the selection stays, a tap still places the caret, and the password is not published.
    /// </remarks>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerReleased(
            e.InitialPressMouseButton is MouseButton.Left
                ? new PointerReleasedEventArgs(
                    this,
                    e.Pointer,
                    this,
                    e.GetPosition(null),
                    e.Timestamp,
                    e.Properties,
                    e.KeyModifiers,
                    MouseButton.None
                )
                : e
        );
    }

    /// <summary>
    /// Copies a secret with the copier the box inherits.
    /// </summary>
    /// <param name="text">The secret to copy.</param>
    /// <returns>
    /// A task that resolves to <see langword="true"/> once the clipboard holds the secret, or to
    /// <see langword="false"/> when there is no copier or it could not copy.
    /// </returns>
    private Task<bool> CopySecretAsync(string text)
    {
        return this.GetValue(SecretCopierProperty)?.Invoke(text) ?? Task.FromResult(false);
    }

    /// <summary>
    /// Copies the selected text as a secret in place of the stock copy.
    /// </summary>
    /// <param name="sender">The box itself.</param>
    /// <param name="e">The event data, marked as handled so the stock text box copies nothing.</param>
    private async void OnCopyingToClipboard(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;

        _ = await this.CopySecretAsync(this.SelectedText);
    }

    /// <summary>
    /// Copies the selected text as a secret in place of the stock cut, then deletes it if it was copied and is
    /// still selected.
    /// </summary>
    /// <param name="sender">The box itself.</param>
    /// <param name="e">The event data, marked as handled so the stock text box cuts nothing.</param>
    private async void OnCuttingToClipboard(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;

        var text = this.SelectedText;

        if (await this.CopySecretAsync(text) && string.Equals(this.SelectedText, text, StringComparison.Ordinal))
        {
            this.SelectedText = string.Empty;
        }
    }

    /// <summary>
    /// The accessibility peer of a <see cref="PasswordTextBox"/>: an edit control whose value is the
    /// masked text while the password is hidden.
    /// </summary>
    /// <param name="owner">The password text box the peer describes.</param>
    private sealed class PasswordTextBoxAutomationPeer(PasswordTextBox owner)
        : ControlAutomationPeer(owner),
            IValueProvider
    {
        /// <summary>
        /// Gets a value indicating whether the text box is read-only.
        /// </summary>
        public bool IsReadOnly => owner.IsReadOnly;

        /// <summary>
        /// Gets the text the peer exposes: one password character per typed character while the text
        /// is masked, and the text itself only while it is revealed on screen.
        /// </summary>
        public string? Value =>
            owner.IsMasked
                ? new string(owner.PasswordChar, owner.Text?.Length ?? 0)
                : owner.Text;

        /// <summary>
        /// Replaces the text, as typing would: anything past the box's maximum length is dropped.
        /// </summary>
        /// <param name="value">The new text.</param>
        public void SetValue(string? value)
        {
            var maxLength = owner.MaxLength;
            owner.Text = maxLength > 0 && value?.Length > maxLength ? value[..maxLength] : value;
        }

        /// <inheritdoc/>
        protected override AutomationControlType GetAutomationControlTypeCore()
        {
            return AutomationControlType.Edit;
        }

        /// <inheritdoc/>
        protected override string? GetPlaceholderTextCore()
        {
            return owner.PlaceholderText;
        }
    }
}
