using System.Windows.Input;
using ICSharpCode.Core.WinForms;
using Xunit;

namespace ICSharpCode.Reporting.Addin.Tests;

public sealed class ReportMenuTests
{
    /// <summary>In OpenDevelop 6.0.0-rc12 nobody has set these, and the right-click menu of an item asks them for each of its commands.</summary>
    [Fact]
    public void Menu_RunsItsCommands_WhereTheIdeDoesNot() => MainThread.Run(() =>
    {
        MenuService.CanExecuteCommand = null;
        MenuService.ExecuteCommand = null;
        Services.MenuCommandService.RunCommands();
        var command = new Probe();
        Assert.False(MenuService.CanExecuteCommand!(command, this));
        MenuService.ExecuteCommand!(command, this);
        Assert.Null(command.Ran);
        command.Enabled = true;
        Assert.True(MenuService.CanExecuteCommand(command, this));
        MenuService.ExecuteCommand(command, this);
        Assert.Same(this, command.Ran);

        // What the IDE sets stays.
        var own = MenuService.CanExecuteCommand = (_, _) => true;
        Services.MenuCommandService.RunCommands();
        Assert.Same(own, MenuService.CanExecuteCommand);
    });

    sealed class Probe : ICommand
    {
        public bool Enabled;
        public object? Ran;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => Enabled;
        public void Execute(object? parameter) => Ran = parameter;
    }
}
