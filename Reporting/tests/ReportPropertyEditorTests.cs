using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.Dialogs;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xunit;
using Button = System.Windows.Controls.Button;
using PropertyGrid = Xceed.Wpf.Toolkit.PropertyGrid.PropertyGrid;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>The buttons that the report items have in the Properties pad, in the property grid of the pad, without showing a dialog.</summary>
public sealed class ReportPropertyEditorTests
{
    [Fact]
    public void TextExpressionAndPictureFile_HaveAButton() => ReportDesignerUndoTests.OnSurface((surface, undo) =>
    {
        var title = Title(surface);
        Assert.NotNull(ButtonOf(EditorOf(title, "Text")));
        Assert.NotNull(ButtonOf(EditorOf(title, "Expression")));
        Assert.NotNull(ButtonOf(EditorOf(new BaseImageItem(), "ImageFileName")));
        Assert.Null(ButtonOf(EditorOf(title, "FormatString")));
    });

    [Fact]
    public void ValueOfTheDialog_IsSetWithOneUndo() => ReportDesignerUndoTests.OnSurface((surface, undo) =>
    {
        string before = Title(surface).Text;
        Click(Title(surface), _ => "First line\r\nSecond line");
        Assert.Equal("First line\r\nSecond line", Title(surface).Text);
        undo.Undo();
        Assert.Equal(before, Title(surface).Text);
        Assert.False(undo.EnableUndo);
    });

    /// <summary>After Cancel, or OK without a change, nothing is there to undo or to save.</summary>
    [Fact]
    public void SameValue_IsNoChange() => ReportDesignerUndoTests.OnSurface((surface, undo) =>
    {
        TypeDescriptor.GetProperties(Title(surface))["Text"]!.SetValue(Title(surface), "First line\nSecond line");
        undo.Undo();
        undo.Redo();
        Click(Title(surface), text => text.ReplaceLineEndings("\r\n"));
        Assert.Equal("First line\nSecond line", Title(surface).Text);
        undo.Undo();
        Assert.False(undo.EnableUndo);
    });

    static BaseTextItem Title(System.ComponentModel.Design.DesignSurface surface)
        => (BaseTextItem)ReportDesignerUndoTests.Items(surface).Single(item => item.Name == "Title1");

    static PropertyItem Row(object item, string property)
        => new PropertyGrid { SelectedObject = item }.Properties.Cast<PropertyItem>().Single(row => row.PropertyName == property);

    /// <summary>The editor the grid makes for the row as soon as the pad shows it.</summary>
    static FrameworkElement EditorOf(object item, string property)
    {
        var row = Row(item, property);
        typeof(PropertyItem).GetMethod("RebuildEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(row, null);
        return row.Editor;
    }

    static Button? ButtonOf(FrameworkElement editor) => (editor as DockPanel)?.Children.OfType<Button>().Single();

    static void Click(object item, Func<string, string> dialog)
        => ButtonOf(new TestEditor(dialog).ResolveEditor(Row(item, "Text")))!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    sealed class TestEditor(Func<string, string> dialog) : DialogButtonEditor
    {
        protected override string EditValue(PropertyItem propertyItem, string value) => dialog(value);
    }
}
