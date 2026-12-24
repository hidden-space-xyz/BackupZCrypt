using Avalonia.Controls;
using Avalonia.Interactivity;

namespace BackupZCrypt.Desktop.Controls;

/// <summary>
/// A list box to choose one of its options, where the user can pick another option but never leave none
/// chosen.
/// </summary>
/// <remarks>
/// The stock list box clears the selection when the selected item is clicked, or chosen from the keyboard,
/// while Ctrl is held. Its always-selected mode does not prevent it either: it selects the first item
/// instead, which would change the choice without the user asking for it.
/// </remarks>
internal sealed class ChoiceListBox : ListBox
{
    /// <summary>
    /// Gets the type whose styles and template the control uses: those of a regular list box.
    /// </summary>
    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <inheritdoc/>
    /// <remarks>
    /// Input on the item that is already selected changes nothing, whatever modifier is held.
    /// </remarks>
    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs)
    {
        return container is ListBoxItem { IsSelected: true } || base.UpdateSelectionFromEvent(container, eventArgs);
    }
}
