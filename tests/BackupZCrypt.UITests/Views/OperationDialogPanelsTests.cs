using BackupZCrypt.Desktop.ViewModels.Operations;
using BackupZCrypt.Desktop.Views;

namespace BackupZCrypt.UITests.Views;

/// <summary>
/// Tests which panel the operation dialog shows in each phase and which command Escape and Enter run on it.
/// </summary>
public sealed class OperationDialogPanelsTests
{
    [Theory]
    [InlineData(OperationPhase.Idle, OperationDialogPanel.None)]
    [InlineData(OperationPhase.Running, OperationDialogPanel.Running)]
    [InlineData(OperationPhase.AwaitingConfirmation, OperationDialogPanel.Warnings)]
    [InlineData(OperationPhase.Completed, OperationDialogPanel.Result)]
    [InlineData((OperationPhase)42, OperationDialogPanel.None)]
    internal void EachPhaseShowsItsOwnPanel(OperationPhase phase, OperationDialogPanel expected)
    {
        Assert.Equal(expected, OperationDialogPanels.For(phase));
    }

    [Fact]
    internal void EscapeBacksOutOfEveryPanel()
    {
        var operation = new OperationSession();

        Assert.Same(operation.CancelOperationCommand, OperationDialogPanels.EscapeCommand(OperationDialogPanel.Running, operation));
        Assert.Same(operation.DismissWarningsCommand, OperationDialogPanels.EscapeCommand(OperationDialogPanel.Warnings, operation));
        Assert.Same(operation.DismissResultCommand, OperationDialogPanels.EscapeCommand(OperationDialogPanel.Result, operation));
        Assert.Null(OperationDialogPanels.EscapeCommand(OperationDialogPanel.None, operation));
        Assert.Null(OperationDialogPanels.EscapeCommand((OperationDialogPanel)42, operation));
    }

    [Fact]
    internal void EnterOnlyClosesTheResultAndNeverConfirmsWarnings()
    {
        var operation = new OperationSession();

        Assert.Same(operation.DismissResultCommand, OperationDialogPanels.EnterCommand(OperationDialogPanel.Result, operation));
        Assert.Null(OperationDialogPanels.EnterCommand(OperationDialogPanel.Warnings, operation));
        Assert.Null(OperationDialogPanels.EnterCommand(OperationDialogPanel.Running, operation));
        Assert.Null(OperationDialogPanels.EnterCommand(OperationDialogPanel.None, operation));
        Assert.Null(OperationDialogPanels.EnterCommand((OperationDialogPanel)42, operation));
    }

    [Fact]
    internal void CommandsNeedAnOperation()
    {
        Assert.Throws<ArgumentNullException>(() => OperationDialogPanels.EscapeCommand(OperationDialogPanel.Result, null!));
        Assert.Throws<ArgumentNullException>(() => OperationDialogPanels.EnterCommand(OperationDialogPanel.Result, null!));
    }
}
