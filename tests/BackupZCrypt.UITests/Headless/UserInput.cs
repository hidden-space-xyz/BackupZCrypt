using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// Drives controls the way a user does, through the headless platform's mouse and keyboard, so the input goes
/// through hit testing, focus, routing, and the controls' own handlers.
/// </summary>
internal static class UserInput
{
    public static void MouseClick(
        this Control control,
        MouseButton button = MouseButton.Left,
        RawInputModifiers modifiers = RawInputModifiers.None
    )
    {
        var topLevel = TopLevelOf(control);
        var point = CenterOf(control, topLevel);

        topLevel.MouseMove(point, modifiers);
        topLevel.MouseDown(point, button, modifiers);
        topLevel.MouseUp(point, button, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    public static void MouseClickAt(this TopLevel topLevel, Point point, MouseButton button = MouseButton.Left)
    {
        topLevel.MouseMove(point);
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
        Dispatcher.UIThread.RunJobs();
    }

    public static void MouseDoubleClick(this Control control, MouseButton button = MouseButton.Left)
    {
        var topLevel = TopLevelOf(control);
        var point = CenterOf(control, topLevel);

        topLevel.MouseMove(point);
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
        topLevel.MouseDown(point, button);
        topLevel.MouseUp(point, button);
        Dispatcher.UIThread.RunJobs();
    }

    public static void TypeText(this TextBox textBox, string text)
    {
        Assert.True(textBox.Focus(), "The text box could not take keyboard focus.");
        TopLevelOf(textBox).KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    public static void PressKey(
        this TopLevel topLevel,
        Key key,
        PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None
    )
    {
        topLevel.KeyPress(key, modifiers, physicalKey, null);
        topLevel.KeyRelease(key, modifiers, physicalKey, null);
        Dispatcher.UIThread.RunJobs();
    }

    public static Point CenterOf(Control control, TopLevel topLevel)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel);
        return center ?? throw new InvalidOperationException("The control is not laid out inside the window.");
    }

    private static TopLevel TopLevelOf(Control control)
    {
        var topLevel = TopLevel.GetTopLevel(control);
        Assert.NotNull(topLevel);
        return topLevel;
    }
}
