using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.Drawing.Design;
using System.Windows.Forms;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.Toolbox;
using ICSharpCode.Reporting.Addin.UndoRedo;
using ICSharpCode.Reporting.Addin.Views;
using ICSharpCode.SharpDevelop.Designer.Shell;
using LibreWinForms.Platform;
using Xunit;
using Surface = ICSharpCode.Reporting.Addin.Tests.ReportDesignerUndoTests;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>The mouse on the design surface. The events take the way of the IDE's own: the WPF host gives them to the surface's root control.</summary>
public sealed class ReportMouseTests
{
    [Fact]
    public void Click_SelectsWhatIsBelow() => OnView(view =>
    {
        foreach (string name in new[] { "ReportHeader", "Title1", "Data1", "ReportDetail", "Row1" })
        {
            view.Click(view.At(name, name.StartsWith("Report", StringComparison.Ordinal) ? 400 : name == "Row1" ? 200 : 20, 10));
            Assert.Equal(name, Assert.IsAssignableFrom<Control>(Assert.Single(view.Selected)).Name);
        }
        Assert.False(view.Undo.EnableUndo, "A click changes nothing.");
    });

    [Fact]
    public void SelectedItem_HasAFrame() => OnView(view =>
    {
        view.Click(view.At("Title1", 20, 10));
        Point corner = view.At("Title1", 202, 22);
        // The handle at the lower right corner is a small square with a black border.
        Assert.True(view.HasBlackNear(corner));
    });

    [Fact]
    public void SelectedLine_HasHandlesAtItsEnds() => OnView(view =>
    {
        view.Input.Drop(ToolboxProvider.Items.Single(tool => tool.Item.DisplayName == "Line").Item, view.Item("ReportDetail").PointToScreen(new Point(300, 30)));
        var line = Surface.Items(view.Surface).OfType<BaseLineItem>().Single();
        line.Size = new Size(200, 40);
        line.ToPoint = new Point(150, 20);
        line.ForeColor = Color.Red;
        Point end = view.At(line.Name, 150, 20);
        view.Click(view.At("Title1", 20, 10));
        Assert.False(view.HasBlackNear(end));
        view.Click(view.At(line.Name, 100, 12));
        Assert.Same(line, Assert.Single(view.Selected));
        Assert.True(view.HasBlackNear(end));
    });

    [Fact]
    public void Drag_MovesTheItem_AndUndoBringsItBack() => OnView(view =>
    {
        view.Drag(view.At("Title1", 20, 10), view.At("Title1", 60, 15));
        Assert.Equal(new Point(80, 25), view.Item("Title1").Location);
        Assert.Equal("ReportHeader", view.Item("Title1").Parent!.Name);
        view.Undo.Undo();
        Assert.Equal(new Point(40, 20), view.Item("Title1").Location);
        Assert.False(view.Undo.EnableUndo, "One drag is one step.");
    });

    [Fact]
    public void Drag_MovesTheItemToAnotherSection_AndUndoBringsItBack() => OnView(view =>
    {
        view.Drag(view.At("Title1", 20, 10), view.At("ReportDetail", 420, 60));
        Assert.Equal("ReportDetail", view.Item("Title1").Parent!.Name);
        Assert.Equal(new Point(400, 50), view.Item("Title1").Location);
        view.Undo.Undo();
        Assert.Equal("ReportHeader", view.Item("Title1").Parent!.Name);
        Assert.Equal(new Point(40, 20), view.Item("Title1").Location);
        Assert.False(view.Undo.EnableUndo, "One drag is one step.");
    });

    [Fact]
    public void Drag_ToThePageBesideTheSections_ChangesNothing() => OnView(view =>
    {
        string before = Surface.Describe(view.Surface);
        view.Drag(view.At("Title1", 20, 10), view.At("ReportDetail", 100, 300));
        Assert.Equal(before, Surface.Describe(view.Surface));
        Assert.False(view.Undo.EnableUndo);
    });

    [Fact]
    public void Handles_ResizeTheItem_AndTheSection() => OnView(view =>
    {
        view.Click(view.At("Title1", 20, 10));
        view.Drag(view.At("Title1", 202, 22), view.At("Title1", 242, 32));
        var resized = view.Item("Title1").Bounds;
        Assert.Equal(new Point(40, 20), resized.Location);
        // A library that resizes by itself lets the edges snap to the lines of the items near by.
        Assert.InRange(resized.Width, 237, 243);
        Assert.InRange(resized.Height, 27, 33);

        // The next section makes room.
        int below = view.Item("ReportDetail").Top;
        view.Click(view.At("ReportHeader", 400, 10));
        view.Drag(view.At("ReportHeader", 350, 102), view.At("ReportHeader", 350, 142));
        int height = view.Item("ReportHeader").Height;
        Assert.InRange(height, 137, 143);
        Assert.Equal(below + height - 100, view.Item("ReportDetail").Top);
    });

    [Fact]
    public void Frame_AroundItems_SelectsThem() => OnView(view =>
    {
        view.Drag(view.At("ReportHeader", 4, 4), view.At("ReportHeader", 320, 70));
        Assert.Equal(["Row1", "Title1"], view.Selected.Cast<Control>().Select(item => item.Name).Order(StringComparer.Ordinal));
        view.Drag(view.At("Title1", 20, 10), view.At("Title1", 30, 12));
        Assert.Equal(new Point(50, 22), view.Item("Title1").Location);
        Assert.Equal(new Point(20, 52), view.Item("Row1").Location);
    });

    [Fact]
    public void SelectedTool_DrawsAnItem() => OnView(view =>
    {
        var toolbox = (IToolboxService)view.Surface.GetService(typeof(IToolboxService));
        var before = Surface.Items(view.Surface).ToList();
        toolbox.SetSelectedToolboxItem(ToolboxProvider.Items.Single(tool => tool.Item.DisplayName == "Rectangle").Item);
        view.Drag(view.At("ReportDetail", 300, 20), view.At("ReportDetail", 420, 70));
        var drawn = Assert.IsType<BaseRectangleItem>(Assert.Single(Surface.Items(view.Surface).Except(before)));
        Assert.Equal(new Rectangle(300, 20, 120, 50), drawn.Bounds);
        Assert.Equal("ReportDetail", drawn.Parent!.Name);
    });

    [Fact]
    public void ToolFromTheToolbox_IsDroppedIntoASection_NotOnThePage() => OnView(view =>
    {
        var before = Surface.Items(view.Surface).ToList();
        var label = ToolboxProvider.Items.Single(tool => tool.Item.DisplayName == "Label").Item;
        Assert.False(view.Input.Drop(label, view.Item("ReportDetail").PointToScreen(new Point(100, 300))));
        Assert.True(view.Input.Drop(label, view.Item("ReportDetail").PointToScreen(new Point(300, 30))));
        var created = Assert.IsType<BaseTextItem>(Assert.Single(Surface.Items(view.Surface).Except(before)));
        Assert.Equal(new Point(300, 30), created.Location);
        Assert.Equal("ReportDetail", created.Parent!.Name);
        // BaseTextItem1 is taken; the other text items have names of their own.
        Assert.Equal("BaseTextItem2", created.Name);
        view.Input.Drop(ToolboxProvider.Items.Single(tool => tool.Item.DisplayName == "DataField").Item, view.Item("ReportDetail").PointToScreen(new Point(300, 60)));
        Assert.Contains(Surface.Items(view.Surface), item => item.Name == "BaseDataItem1");
    });

    [Fact]
    public void EndOfALine_FollowsTheMouse_AndUndoBringsItBack() => OnView(view =>
    {
        view.Input.Drop(ToolboxProvider.Items.Single(tool => tool.Item.DisplayName == "Line").Item, view.Item("ReportDetail").PointToScreen(new Point(300, 30)));
        BaseLineItem Line() => Surface.Items(view.Surface).OfType<BaseLineItem>().Single();
        var line = Line();
        line.Size = new Size(200, 40);
        Point before = line.FromPoint;
        view.Drag(view.At(line.Name, before.X, before.Y), view.At(line.Name, before.X + 40, before.Y + 8));
        Assert.Equal(new Point(before.X + 40, before.Y + 8), Line().FromPoint);
        Assert.Equal(new Point(300, 30), Line().Location);
        view.Undo.Undo();
        Assert.Equal(before, Line().FromPoint);
    });

    [Fact]
    public void DrawnLine_HasTheSizeItWasDrawnWith_AndItsEndsFollowTheMouse() => OnView(view =>
    {
        var toolbox = (IToolboxService)view.Surface.GetService(typeof(IToolboxService));
        toolbox.SetSelectedToolboxItem(ToolboxProvider.Items.Single(tool => tool.Item.DisplayName == "Line").Item);
        view.Drag(view.At("ReportDetail", 300, 20), view.At("ReportDetail", 440, 70));
        toolbox.SetSelectedToolboxItem(null);
        BaseLineItem Line() => Surface.Items(view.Surface).OfType<BaseLineItem>().Single();
        Assert.Equal(new Rectangle(300, 20, 140, 50), Line().Bounds);
        Assert.Equal((new Point(10, 25), new Point(130, 25)), (Line().FromPoint, Line().ToPoint));

        view.Drag(view.At(Line().Name, 130, 25), view.At(Line().Name, 120, 40));
        Assert.Equal(new Rectangle(300, 20, 140, 50), Line().Bounds);
        Assert.Equal(new Point(120, 40), Line().ToPoint);
        view.Undo.Undo();
        Assert.Equal(new Point(130, 25), Line().ToPoint);
        view.Undo.Undo();
        Assert.Empty(Surface.Items(view.Surface).OfType<BaseLineItem>());
        Assert.False(view.Undo.EnableUndo, "Drawing a line is one step.");
    });

    /// <summary>The Properties pad listens to the events of the items it shows. That is no change of the report.</summary>
    [Fact]
    public void ItemsInTheProperties_ChangeNothing() => OnView(view =>
    {
        foreach (string name in new[] { "ReportDetail", "Title1" })
        {
            var item = view.Item(name);
            EventHandler listener = (_, _) => { };
            TypeDescriptor.GetProperties(item)["BackColor"]!.AddValueChanged(item, listener);
            Assert.False(view.Undo.EnableUndo);
            TypeDescriptor.GetProperties(item)["BackColor"]!.RemoveValueChanged(item, listener);
            Assert.False(view.Undo.EnableUndo);
        }
        var changed = view.Item("Title1");
        TypeDescriptor.GetProperties(changed)["BackColor"]!.SetValue(changed, Color.Blue);
        Assert.True(view.Undo.EnableUndo);
        view.Undo.Undo();
        Assert.NotEqual(Color.Blue, changed.BackColor);
        Assert.False(view.Undo.EnableUndo, "One change is one step.");
    });

    [Fact]
    public void TextRectangleAndImage_HaveCommonProperties() => OnView(view =>
    {
        foreach (string tool in new[] { "Rectangle", "Image" })
            view.Input.Drop(ToolboxProvider.Items.Single(item => item.Item.DisplayName == tool).Item, view.Item("ReportDetail").PointToScreen(new Point(300, tool == "Image" ? 80 : 30)));
        var items = Surface.Items(view.Surface).Where(item => item.Name is "Title1" or "BaseRectangleItem1" or "BaseImageItem1").ToArray<object>();
        Assert.Equal(3, items.Length);
        var common = TypeDescriptor.GetProperties(new DesignerMultiPropertyAdapter(items));
        Assert.NotNull(common["Size"]);
        // One value for all three is one step.
        var before = items.Cast<Control>().Select(item => item.BackColor).ToArray();
        common["BackColor"]!.SetValue(null, Color.Blue);
        Assert.All(items.Cast<Control>(), item => Assert.Equal(Color.Blue.ToArgb(), item.BackColor.ToArgb()));
        view.Undo.Undo();
        Assert.Equal(before, items.Cast<Control>().Select(item => item.BackColor));
    });

    [Fact]
    public void ClickOnTheEmptyTray_SelectsTheReport() => OnView(view =>
    {
        var host = (IDesignerHost)view.Surface.GetService(typeof(IDesignerHost));
        var tray = (Control)host.GetService(typeof(System.Windows.Forms.Design.ComponentTray));
        view.Click(view.At("Title1", 20, 10));
        var empty = new Point(tray.Width - 20, tray.Height - 8);
        Assert.NotNull(tray.GetChildAtPoint(empty));
        view.Click(view.Root.PointToClient(tray.PointToScreen(empty)));
        Assert.Same(host.RootComponent, Assert.Single(view.Selected));
    });

    static void OnView(Action<View> test) => Surface.OnSurface((surface, undo) => test(new View(surface, undo)));

    sealed class View
    {
        public readonly DesignSurface Surface;
        public readonly ReportDesignerUndoEngine Undo;
        public readonly DesignSurfaceInput Input;
        public readonly Control Root;

        public View(DesignSurface surface, ReportDesignerUndoEngine undo)
        {
            Surface = surface;
            Undo = undo;
            Root = (Control)surface.View;
            Root.Size = new Size(900, 700);
            Root.CreateControl();
            Input = DesignSurfaceInput.Attach(surface);
        }

        public IEnumerable<object> Selected => ((ISelectionService)Surface.GetService(typeof(ISelectionService))).GetSelectedComponents().Cast<object>();

        public AbstractItem Item(string name) => ReportDesignerUndoTests.Items(Surface).Single(item => item.Name == name);

        /// <summary>A point of an item, as the root control counts it.</summary>
        public Point At(string name, int x, int y) => Root.PointToClient(Item(name).PointToScreen(new Point(x, y)));

        public bool HasBlackNear(Point at)
        {
            using var bitmap = new Bitmap(900, 700);
            using (var graphics = Graphics.FromImage(bitmap))
                LibreControlHosting.Paint(Root, graphics, new Rectangle(0, 0, 900, 700));
            return Enumerable.Range(-6, 13).Any(offset => bitmap.GetPixel(at.X + offset, at.Y).ToArgb() == Color.Black.ToArgb());
        }

        public void Click(Point at) => Drag(at, at);

        public void Drag(Point from, Point to)
        {
            Send(LibreInputEventKind.PointerMove, from);
            Send(LibreInputEventKind.PointerDown, from);
            for (int step = 1; step <= 4 && from != to; step++)
                Send(LibreInputEventKind.PointerMove, new Point(from.X + (to.X - from.X) * step / 4, from.Y + (to.Y - from.Y) * step / 4));
            Send(LibreInputEventKind.PointerUp, to);
        }

        void Send(LibreInputEventKind kind, Point at) => LibreControlHosting.DispatchInput(Root,
            new LibreInputEvent(kind, 0, default, default, null, new LibrePoint(at.X, at.Y), default, LibrePointerButton.Primary));
    }
}
