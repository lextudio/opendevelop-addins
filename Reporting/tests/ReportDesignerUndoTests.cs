using System.ComponentModel;
using System.ComponentModel.Design;
using System.ComponentModel.Design.Serialization;
using System.Drawing;
using System.Windows.Forms;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.Designer;
using ICSharpCode.Reporting.Addin.UndoRedo;
using Xunit;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>Undo of the report designer, on the design surface with the add-in's own root designer, items and undo engine.</summary>
public sealed class ReportDesignerUndoTests
{
    [Fact]
    public void DeletedItem_ComesBack() => OnSurface((surface, undo) => DeleteUndoRedo(surface, undo, "Title1"));

    [Fact]
    public void DeletedRow_ComesBackWithItsContent() => OnSurface((surface, undo) => DeleteUndoRedo(surface, undo, "Row1"));

    [Fact]
    public void DeletedItems_ComeBackWithOneUndo() => OnSurface((surface, undo) => DeleteUndoRedo(surface, undo, "Title1", "Row1", "Total"));

    /// <summary>The design surface keeps long texts as resources, for which .NET no longer has the formatter.</summary>
    [Fact]
    public void ItemWithALongText_ComesBack() => OnSurface((surface, undo) =>
    {
        var title = Items(surface).Single(item => item.Name == "Title1");
        string text = string.Concat(Enumerable.Repeat("A text with \"quotes\", a \\ and\r\na second line. ", 20));
        TypeDescriptor.GetProperties(title)["Text"]!.SetValue(title, text);
        undo.Undo();
        undo.Redo();
        Assert.Equal(text, Items(surface).Single(item => item.Name == "Title1").Text);
        string before = Describe(surface);
        Delete(surface, "Title1");
        undo.Undo();
        Assert.Equal(before, Describe(surface));
    });

    [Fact]
    public void Sections_CannotBeDeleted() => OnSurface((surface, undo) =>
    {
        string before = Describe(surface);
        foreach (var command in new[] { StandardCommands.Delete, StandardCommands.Cut }) {
            Run(surface, command, "ReportHeader");
            Run(surface, command, "Total", "ReportHeader");
            Assert.False(((IMenuCommandService)surface.GetService(typeof(IMenuCommandService))).FindCommand(command)!.Enabled);
        }
        Assert.Equal(before, Describe(surface));
        Assert.False(undo.EnableUndo);
    });

    [Fact]
    public void ItemsWithoutANameOfTheirOwn_GetOne_AndComeBack() => OnSurface((surface, undo) =>
    {
        // Two items of the report are called Title1 and one has no name.
        Assert.Equal(["BaseTextItem1", "Data1", "ReportDetail", "ReportHeader", "Row1", "Title1", "Title1_1", "Total"],
            Items(surface).Select(item => item.Site.Name).Order(StringComparer.Ordinal));
        Assert.All(Items(surface), item => Assert.Equal(item.Site.Name, item.Name));
        DeleteUndoRedo(surface, undo, "Title1_1", "BaseTextItem1");
    });

    [Fact]
    public void ANewChange_ForgetsWhatWasUndone() => OnSurface((surface, undo) =>
    {
        Delete(surface, "Title1");
        undo.Undo();
        Assert.True(undo.EnableRedo);
        Delete(surface, "Row1");
        Assert.False(undo.EnableRedo);
    });

    /// <summary>What the Properties pad does with a margin: the sections move at once, and Undo moves them back.</summary>
    [Fact]
    public void ChangedMargin_MovesTheSections() => OnSurface((surface, undo) =>
    {
        var settings = surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single();
        int before = settings.LeftMargin;
        Assert.All(Items(surface).OfType<BaseSection>(), section => Assert.Equal(before, section.Left));
        var host = (IDesignerHost)surface.GetService(typeof(IDesignerHost));
        using (var transaction = host.CreateTransaction("LeftMargin")) {
            TypeDescriptor.GetProperties(settings)["LeftMargin"]!.SetValue(settings, before + 30);
            transaction.Commit();
        }
        Assert.All(Items(surface).OfType<BaseSection>(), section => Assert.Equal(before + 30, section.Left));
        undo.Undo();
        Assert.Equal(before, surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single().LeftMargin);
        Assert.All(Items(surface).OfType<BaseSection>(), section => Assert.Equal(before, section.Left));

        // The rows of the pad set a value without a transaction.
        settings = surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single();
        TypeDescriptor.GetProperties(settings)["LeftMargin"]!.SetValue(settings, before + 30);
        Assert.All(Items(surface).OfType<BaseSection>(), section => Assert.Equal(before + 30, section.Left));
        undo.Undo();
        Assert.All(Items(surface).OfType<BaseSection>(), section => Assert.Equal(before, section.Left));
    });

    /// <summary>The page follows Landscape and PageSize at once, and Undo too. The rows of the Properties pad write through a binding. If
    /// ReportSettings had INotifyPropertyChanged, that would set the property past the designer, and the change would be lost.</summary>
    [Fact]
    public void ChangedPage_IsShownAtOnce() => OnSurface((surface, undo) =>
    {
        var settings = surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single();
        var host = (IDesignerHost)surface.GetService(typeof(IDesignerHost));
        var page = (System.Windows.Forms.Control)host.RootComponent;
        void Shows(System.Drawing.Size size)
        {
            Assert.Equal(size, settings.PageSize);
            Assert.Equal(size, page.Size);
        }
        var changed = new List<string>();
        ((IComponentChangeService)host.GetService(typeof(IComponentChangeService))).ComponentChanged += (_, e) => changed.Add(e.Member?.Name ?? "");
        void Set(string name, object value)
        {
            var row = new System.Windows.FrameworkElement();
            row.SetBinding(System.Windows.FrameworkElement.TagProperty,
                new System.Windows.Data.Binding(name) { Source = settings, Mode = System.Windows.Data.BindingMode.TwoWay });
            changed.Clear();
            row.Tag = value;
            Assert.Equal(value, TypeDescriptor.GetProperties(settings)[name]!.GetValue(settings));
            Assert.Contains(name, changed);
        }

        Set("ReportName", "Changed");
        Set("Landscape", false);
        Set("PageSize", new System.Drawing.Size(850, 1100));
        Shows(new(850, 1100));
        Set("Landscape", true);
        Shows(new(1100, 850));
        undo.Undo();
        Shows(new(850, 1100));
        undo.Redo();
        Shows(new(1100, 850));
        Set("Landscape", false);
        Shows(new(850, 1100));
        // A new margin does not take back the height that the user gave the page.
        page.Height = 700;
        Set("TopMargin", settings.TopMargin + 10);
        Assert.Equal(700, page.Height);
    });

    /// <summary>After a click on Landscape the pad shows the turned PageSize in the same row, so that the focus stays where it is.</summary>
    [Fact]
    public void PropertiesPad_ShowsTheTurnedPage() => OnSurface((surface, undo) =>
    {
        var settings = surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single();
        settings.PageSize = new(850, 1100);
        var pad = new Xceed.Wpf.Toolkit.PropertyGrid.PropertyGrid { SelectedObject = settings };
        Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem Row(string name) => pad.Properties.Cast<Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem>().Single(row => row.PropertyName == name);
        var size = Row("PageSize");
        Assert.Equal(new System.Drawing.Size(850, 1100), size.Value);
        Row("Landscape").Value = true;
        pad.Update();
        Assert.Same(size, Row("PageSize"));
        Assert.Equal(new System.Drawing.Size(1100, 850), size.Value);
        Assert.True(undo.EnableUndo);
    });

    /// <summary>The border of the design view is behind the text, which begins at the left edge.</summary>
    [Fact]
    public void Border_DoesNotCoverTheText() => MainThread.Run(() =>
    {
        using var item = new DesignableItems.BaseTextItem { Text = "EEE", Size = new(100, 24), Font = new("Arial", 12) };
        using var picture = new System.Drawing.Bitmap(100, 24);
        using (var graphics = System.Drawing.Graphics.FromImage(picture))
            item.Draw(graphics);
        using var text = new System.Drawing.Bitmap(100, 24);
        using (var graphics = System.Drawing.Graphics.FromImage(text)) {
            graphics.Clear(System.Drawing.Color.White);
            using var format = BaseClasses.TextDrawer.BuildStringFormat(System.Drawing.StringTrimming.EllipsisCharacter, System.Windows.TextAlignment.Left);
            BaseClasses.TextDrawer.DrawString(graphics, item.Text, item.Font, System.Drawing.Brushes.Black, new System.Drawing.Rectangle(0, 0, 100, 24), format);
        }
        var stem = (from x in Enumerable.Range(0, 100) from y in Enumerable.Range(0, 24) where text.GetPixel(x, y).GetBrightness() < 0.2 select (x, y)).ToList();
        Assert.NotEmpty(stem);
        Assert.All(stem, point => Assert.True(picture.GetPixel(point.x, point.y).GetBrightness() < 0.3, $"{point}"));
    });

    static void DeleteUndoRedo(DesignSurface surface, ReportDesignerUndoEngine undo, params string[] names)
    {
        string before = Describe(surface);
        Delete(surface, names);
        string deleted = Describe(surface);
        Assert.All(names, name => Assert.DoesNotContain(Items(surface), item => item.Name == name));
        Assert.True(undo.EnableUndo, "Nothing to undo.");
        undo.Undo();
        Assert.Equal(before, Describe(surface));
        Assert.False(undo.EnableUndo, "One Delete is one step.");
        undo.Redo();
        Assert.Equal(deleted, Describe(surface));
        undo.Undo();
        Assert.Equal(before, Describe(surface));
    }

    /// <summary>What the Delete key and the menu do: select, then the design surface's own Delete command.</summary>
    static void Delete(DesignSurface surface, params string[] names) => Run(surface, StandardCommands.Delete, names);

    /// <summary>Selects the items and runs a command as its key does.</summary>
    internal static void Run(DesignSurface surface, CommandID command, params string[] names)
    {
        Select(surface, names);
        Run(surface, command);
    }

    internal static void Run(DesignSurface surface, CommandID command)
        => Assert.True(((IMenuCommandService)surface.GetService(typeof(IMenuCommandService))).GlobalInvoke(command), command + " was not run.");

    internal static void Select(DesignSurface surface, params string[] names)
    {
        var selection = (ISelectionService)surface.GetService(typeof(ISelectionService));
        selection.SetSelectedComponents(names.Select(name => Items(surface).Single(item => item.Name == name)).ToArray(), SelectionTypes.Replace);
    }

    internal static IEnumerable<AbstractItem> Items(DesignSurface surface) => surface.ComponentContainer.Components.OfType<AbstractItem>();

    /// <summary>Every item with its container and its properties. The order within a container is not part of a report's look.</summary>
    internal static string Describe(DesignSurface surface) => string.Join('\n', Items(surface).Select(item => item.Name + " in " + item.Parent?.Name + ": "
        + string.Join(", ", TypeDescriptor.GetProperties(item).Cast<PropertyDescriptor>()
            .Where(property => property.Name is "Location" or "Size" or "BackColor" or "ForeColor" or "Font" or "Text" or "FormatString" or "StringTrimming"
                or "ContentAlignment" or "TextAlignment" or "CanGrow" or "CanShrink" or "DataType" or "DrawBorder" or "FrameColor" or "Expression" or "ColumnName")
            .Select(property => property.Name + "=" + property.GetValue(item)).Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal));

    /// <summary>Stands in for the system's clipboard, which belongs to the user of the machine.</summary>
    internal sealed class TestClipboard
    {
        public string Text = "";
    }

    internal static void OnSurface(Action<DesignSurface, ReportDesignerUndoEngine> test, TestClipboard? clipboard = null, DesignerLoader? loader = null)
    {
        clipboard ??= new TestClipboard();
        MainThread.Run(() =>
        {
            var services = new ServiceContainer();
            using var surface = new DesignSurface(services);
            services.AddService(typeof(IMenuCommandService), new MenuCommandService(surface));
            services.AddService(typeof(System.Drawing.Design.IToolboxService), new Services.ToolboxService());
            surface.BeginLoad(loader ?? new Loader());
            Assert.True(surface.IsLoaded, string.Join('\n', surface.LoadErrors.Cast<object>()));
            // The designer adds this after loading, too. Undo finds new items by their names.
            services.AddService(typeof(INameCreationService), new Services.NameCreationService());
            using var undo = new ReportDesignerUndoEngine((IDesignerHost)surface.GetService(typeof(IDesignerHost)));
            new ReportEditCommands((IDesignerHost)surface.GetService(typeof(IDesignerHost)), () => clipboard.Text, text => clipboard.Text = text);
            test(surface, undo);
        });
    }

    /// <summary>Puts a report into the designer the way ReportDefinitionDeserializer does: whole sections, which the root designer takes apart.</summary>
    sealed class Loader : BasicDesignerLoader
    {
        public override void BeginLoad(IDesignerLoaderHost host)
        {
            host.AddService(typeof(ComponentSerializationService), new CodeDomComponentSerializationService(host));
            base.BeginLoad(host);
        }

        protected override void PerformFlush(IDesignerSerializationManager serializationManager) { }

        protected override void PerformLoad(IDesignerSerializationManager serializationManager)
        {
            serializationManager.AddSerializationProvider(Services.TextSerializationProvider.Instance);
            LoaderHost.CreateComponent(typeof(BaseTextItem).Assembly.GetType("ICSharpCode.Reporting.Addin.Designer.RootReportModel", true), "RootReportModel");
            LoaderHost.Container.Add(new DesignableItems.ReportSettings());
            var header = new BaseSection { Name = "ReportHeader", Size = new Size(700, 100) };
            var title = new BaseTextItem {
                Name = "Title1", Text = "Hello", Location = new Point(40, 20), Size = new Size(200, 20), Font = new Font("Arial", 14, FontStyle.Bold),
                ForeColor = Color.Red, FormatString = "0.00", Expression = "=1+1", CanGrow = true, DrawBorder = true,
            };
            var row = new BaseRowItem { Name = "Row1", Location = new Point(10, 50), Size = new Size(300, 30) };
            row.Controls.Add(new BaseDataItem { Name = "Data1", ColumnName = "Price", Location = new Point(5, 5), Size = new Size(90, 20) });
            header.Controls.AddRange([title, row]);
            LoaderHost.Container.Add(header);
            var detail = new BaseSection { Name = "ReportDetail", Size = new Size(700, 120) };
            detail.Controls.AddRange([
                new BaseTextItem { Name = "Total", Text = "Sum", Location = new Point(1, 2) },
                new BaseTextItem { Name = "Title1", Text = "Same name", Location = new Point(3, 40) },
                new BaseTextItem { Text = "No name", Location = new Point(5, 80) },
            ]);
            LoaderHost.Container.Add(detail);
        }
    }
}
