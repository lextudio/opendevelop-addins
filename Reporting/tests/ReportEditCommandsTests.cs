using System.ComponentModel.Design;
using System.Drawing;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.UndoRedo;
using Xunit;
using static ICSharpCode.Reporting.Addin.Tests.ReportDesignerUndoTests;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>Cut, Copy, Paste, Delete and Select All on the design surface, with a clipboard of the test's own.</summary>
public sealed class ReportEditCommandsTests
{
    [Fact]
    public void CopiedItem_IsPastedBesideTheOriginal_AndSelected() => OnSurface((surface, undo) =>
    {
        Run(surface, StandardCommands.Copy, "Title1");
        PasteUndoRedo(surface, undo, "Title1_2"); // Title1_1 is there already.
        var original = Item(surface, "Title1");
        var copy = Assert.IsType<BaseTextItem>(Item(surface, "Title1_2"));
        Assert.Same(original.Parent, copy.Parent);
        Assert.NotEqual(original.Location, copy.Location);
        Assert.Equal(("Hello", Color.Red.ToArgb(), "0.00", "=1+1", true, original.Font, original.Size),
            (copy.Text, copy.ForeColor.ToArgb(), copy.FormatString, copy.Expression, copy.DrawBorder, copy.Font, copy.Size));
    });

    [Fact]
    public void CutItem_IsPastedIntoTheSelectedSection() => OnSurface((surface, undo) =>
    {
        string before = Describe(surface);
        Run(surface, StandardCommands.Cut, "Title1");
        Assert.DoesNotContain(Items(surface), item => item.Name == "Title1");
        undo.Undo();
        Assert.Equal(before, Describe(surface));
        undo.Redo();
        Select(surface, "ReportDetail");
        PasteUndoRedo(surface, undo, "Title1");
        Assert.Equal("ReportDetail", Item(surface, "Title1").Parent!.Name);
        Assert.Equal(new Point(40, 20), Item(surface, "Title1").Location);
    });

    /// <summary>The copied row is still selected, and its copy belongs beside it.</summary>
    [Fact]
    public void CopiedRow_IsPastedWithItsContentBesideTheOriginal() => OnSurface((surface, undo) =>
    {
        Run(surface, StandardCommands.Copy, "Row1", "Data1");
        PasteUndoRedo(surface, undo, "Row1_1");
        Assert.Equal("ReportHeader", Item(surface, "Row1_1").Parent!.Name);
        Assert.Equal("Price", Assert.IsType<BaseDataItem>(Assert.Single(Item(surface, "Row1_1").Controls)).ColumnName);
        Assert.Equal("Data1_1", Assert.Single(Item(surface, "Row1_1").Controls.Cast<AbstractItem>()).Name);
    });

    [Fact]
    public void CopiedItem_IsPastedIntoTheSelectedRow_InItsVisiblePart() => OnSurface((surface, undo) =>
    {
        Item(surface, "Total").Location = new Point(1000, 1000);
        Run(surface, StandardCommands.Copy, "Total");
        Select(surface, "Row1");
        Run(surface, StandardCommands.Paste);
        var row = Item(surface, "Row1");
        var pasted = Item(surface, "Total_1");
        Assert.Same(row, pasted.Parent);
        Assert.True(pasted.Left < row.Width && pasted.Top < row.Height, pasted.Bounds.ToString());
    });

    [Fact]
    public void SeveralItems_AreOneStep() => OnSurface((surface, undo) =>
    {
        Run(surface, StandardCommands.Copy, "Title1", "Total");
        PasteUndoRedo(surface, undo, "Title1_2", "Total_1");
        PasteUndoRedo(surface, undo, "Title1_3", "Total_2");
    });

    [Fact]
    public void CutRow_IsPastedIntoAnotherReport()
    {
        var clipboard = new TestClipboard();
        OnSurface((surface, undo) => Run(surface, StandardCommands.Cut, "Row1"), clipboard);
        OnSurface((surface, undo) =>
        {
            Select(surface, "ReportDetail");
            PasteUndoRedo(surface, undo, "Row1_1"); // This report has a Row1 with a Data1 of its own.
            Assert.Equal("ReportDetail", Item(surface, "Row1_1").Parent!.Name);
            Assert.Equal("Data1_1", Assert.Single(Item(surface, "Row1_1").Controls.Cast<AbstractItem>()).Name);
        }, clipboard);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Hello", false)]
    [InlineData("<BaseTextItem />", false)]
    [InlineData("<ReportItems>", true)] // Only Paste reads the rest.
    [InlineData("<ReportItems><BaseSection /></ReportItems>", true)]
    [InlineData("<ReportItems><Unknown /></ReportItems>", true)]
    public void ForeignText_IsNotPasted(string text, bool enabled) => OnSurface((surface, undo) =>
    {
        string before = Describe(surface);
        Assert.Equal(enabled, Enabled(surface, StandardCommands.Paste));
        Run(surface, StandardCommands.Paste);
        Assert.Equal(before, Describe(surface));
        Assert.False(undo.EnableUndo);
    }, new TestClipboard { Text = text });

    [Fact]
    public void ReportParts_AreNotCopied() => OnSurface((surface, undo) =>
    {
        Assert.False(Enabled(surface, StandardCommands.Paste));
        Select(surface, "ReportHeader");
        Assert.False(Enabled(surface, StandardCommands.Copy));
        Assert.False(Enabled(surface, StandardCommands.Cut));
        Select(surface, "Title1");
        Assert.True(Enabled(surface, StandardCommands.Copy));
        Run(surface, StandardCommands.Copy);
        Assert.True(Enabled(surface, StandardCommands.Paste));
    });

    [Fact]
    public void SelectAll_ThenDelete_LeavesTheSectionsAndTheSettings() => OnSurface((surface, undo) =>
    {
        string before = Describe(surface);
        Run(surface, StandardCommands.SelectAll);
        Assert.Equal(["BaseTextItem1", "Row1", "Title1", "Title1_1", "Total"], Selected(surface));
        Run(surface, StandardCommands.Delete);
        Assert.Equal(["ReportDetail", "ReportHeader"], Items(surface).Select(item => item.Name).Order());
        undo.Undo();
        Assert.Equal(before, Describe(surface));

        var settings = surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single();
        ((ISelectionService)surface.GetService(typeof(ISelectionService))).SetSelectedComponents(new[] { settings }, SelectionTypes.Replace);
        Assert.False(Enabled(surface, StandardCommands.Delete));
        Run(surface, StandardCommands.Delete);
        Assert.Contains(settings, surface.ComponentContainer.Components.Cast<object>());
    });

    /// <summary>What was pasted is selected.</summary>
    static void PasteUndoRedo(DesignSurface surface, ReportDesignerUndoEngine undo, params string[] pastedNames)
    {
        string before = Describe(surface);
        Run(surface, StandardCommands.Paste);
        string pasted = Describe(surface);
        Assert.Equal(pastedNames, Selected(surface));
        Assert.NotEqual(before, pasted);
        undo.Undo();
        Assert.Equal(before, Describe(surface));
        undo.Redo();
        Assert.Equal(pasted, Describe(surface));
    }

    /// <summary>The namespace ICSharpCode.Reporting.Items hides the imported method.</summary>
    static IEnumerable<AbstractItem> Items(DesignSurface surface) => ReportDesignerUndoTests.Items(surface);

    static AbstractItem Item(DesignSurface surface, string name) => Items(surface).Single(item => item.Name == name);

    static bool Enabled(DesignSurface surface, CommandID command)
        => ((IMenuCommandService)surface.GetService(typeof(IMenuCommandService))).FindCommand(command)!.Enabled;

    static IEnumerable<string> Selected(DesignSurface surface) => ((ISelectionService)surface.GetService(typeof(ISelectionService)))
        .GetSelectedComponents().Cast<AbstractItem>().Select(item => item.Name).Order(StringComparer.Ordinal);
}
