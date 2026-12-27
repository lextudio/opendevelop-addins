using System.ComponentModel.Design;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Xunit;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ICSharpCode.Reporting.Addin.Tests;

public sealed class ReportMenuTests
{
    /// <summary>The focus is in the menu while it is open, so its commands have to name the host of the design surface, which runs them.</summary>
    [Fact]
    public void Commands_GoToTheHost_AndVerbsAreAGroupAtTheEnd() => MainThread.Run(() =>
    {
        bool copied = false, ran = false;
        var host = new ContentControl();
        host.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => copied = true, (_, e) => e.CanExecute = true));
        using var services = new ServiceContainer();
        var service = new Services.MenuCommandService(host, services);
        service.AddVerb(new DesignerVerb("Add Row", (_, _) => ran = true));

        var copy = new MenuItem { Command = ApplicationCommands.Copy };
        var items = service.Complete(new object[] { copy }).Cast<object>().ToArray();

        Assert.Same(copy, items[0]);
        Assert.True(ApplicationCommands.Copy.CanExecute(null, copy.CommandTarget));
        ApplicationCommands.Copy.Execute(null, copy.CommandTarget);
        Assert.True(copied);
        Assert.IsType<Separator>(items[1]);
        var verb = Assert.IsType<MenuItem>(items[2]);
        Assert.Equal("Add Row", verb.Header);
        verb.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(ran);
        Assert.Equal(3, items.Length);
    });

    [Fact]
    public void FailureOfTheMenu_StaysInTheDesigner() => ReportDesignerUndoTests.OnSurface((surface, _) =>
    {
        ReportDesignerUndoTests.Select(surface, "Title1");
        // Without a host the menu cannot open.
        var service = new Services.MenuCommandService(null!, surface);
        service.AddVerb(new DesignerVerb("Add Row", (_, _) => { }));
        service.ShowContextMenu(System.Windows.Forms.Design.MenuCommands.SelectionMenu, 0, 0);
    });
}
