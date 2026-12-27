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

    [Fact]
    public void GroupsAndSorting_AreEditedWithUndoAndRedo() => ReportDesignerUndoTests.OnSurface((surface, undo) =>
    {
        ReportSettings Settings() => surface.ComponentContainer.Components.OfType<ReportSettings>().Single();
        string Columns() => string.Join(", ", Settings().GroupColumnsCollection.Concat(Settings().SortColumnsCollection).Select(column =>
            column.GetType().Name + " " + column.ColumnName + " " + ((ICSharpCode.Reporting.Items.SortColumn)column).SortDirection));
        void Edit<T>(string property, Func<List<T>, bool> dialog) where T : ICSharpCode.Reporting.Items.SortColumn, new()
            => ButtonOf(new TestColumnEditor<T>(dialog).ResolveEditor(Row(Settings(), property)))!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.NotNull(ButtonOf(EditorOf(Settings(), "GroupColumnsCollection")));
        Assert.NotNull(ButtonOf(EditorOf(Settings(), "SortColumnsCollection")));
        Edit<GroupColumn>("GroupColumnsCollection", columns => { columns.Add(new GroupColumn { ColumnName = "City", SortDirection = ListSortDirection.Descending }); return true; });
        Edit<SortColumn>("SortColumnsCollection", columns => { columns.Add(new SortColumn { ColumnName = "Name" }); return true; });
        Edit<GroupColumn>("GroupColumnsCollection", columns => { columns[0].ColumnName = "Country"; return true; });
        Assert.Equal("Country", ((DockPanel)EditorOf(Settings(), "GroupColumnsCollection")).Children.OfType<TextBlock>().Single().Text);
        // Closed without OK.
        Edit<GroupColumn>("GroupColumnsCollection", columns => { columns[0].ColumnName = "Continent"; return false; });
        var states = new List<string> { Columns() };
        while (undo.EnableUndo) {
            undo.Undo();
            states.Add(Columns());
        }
        Assert.Equal(["GroupColumn Country Descending, SortColumn Name Ascending", "GroupColumn City Descending, SortColumn Name Ascending", "GroupColumn City Descending", ""], states);
        while (undo.EnableRedo)
            undo.Redo();
        Assert.Equal(states[0], Columns());
    });

    [Fact]
    public void CollectionDialog_HasTranslatedButtons() => MainThread.Run(() =>
    {
        var dialog = SortingCollectionEditor.CreateDialog([new SortColumn { ColumnName = "Name" }]);
        var content = (FrameworkElement)dialog.Content;
        content.Measure(new System.Windows.Size(600, 400));
        content.Arrange(new Rect(0, 0, 600, 400));
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
        var types = (System.Windows.Controls.ComboBox)dialog.CollectionControl.Template.FindName("PART_NewItemTypesComboBox", dialog.CollectionControl);
        Assert.Equal([typeof(SortColumn)], types.Items.Cast<Type>());
        Assert.Equal("Name", ((SortColumn)Assert.Single(dialog.CollectionControl.Items)).ColumnName);
        DialogButtons.Translate(content, name => "&" + name);
        Assert.Equal(["_Global.AddButtonText", "_Global.CancelButtonText", "_Global.OKButtonText"], Buttons(content).Select(button => button.Content).OfType<string>().Order());

        static IEnumerable<Button> Buttons(DependencyObject element) => Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(element))
            .Select(index => System.Windows.Media.VisualTreeHelper.GetChild(element, index)).SelectMany(child => child is Button button ? [button] : Buttons(child));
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

    sealed class TestColumnEditor<T>(Func<List<T>, bool> dialog) : ColumnCollectionEditor<T> where T : ICSharpCode.Reporting.Items.SortColumn, new()
    {
        protected override bool ShowDialog(List<T> columns, string title, Window owner) => dialog(columns);
    }
}
