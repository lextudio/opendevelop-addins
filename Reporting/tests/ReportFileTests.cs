using System.ComponentModel;
using System.ComponentModel.Design;
using System.ComponentModel.Design.Serialization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.DesignerBinding;
using ICSharpCode.Reporting.Addin.UndoRedo;
using Xunit;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>Opening and saving a report of SharpDevelop 4 with much that this designer does not know: Samples/EventLog.srd, one of its samples.</summary>
public class ReportFileTests
{
    [Fact]
    public void SavingAfterOneChange_ChangesNothingElse() => OnReport(Sample(), (surface, undo, original) =>
    {
        var title = Item<BaseTextItem>(surface, original, "BaseTextItem");
        TypeDescriptor.GetProperties(title)["Text"]!.SetValue(title, "Changed");
        var changed = new XElement(original);
        changed.Descendants("BaseTextItem").Single(item => item.Element("Name")!.Value == title.Name).Element("Text")!.Value = "Changed";
        Assert.Equal(Values(changed), Values(Save(surface), like: changed));
    });

    /// <summary>Undo creates new items, which need what the old ones kept.</summary>
    [Fact]
    public void ItemsThatUndoBringsBack_AreSavedAsBefore() => OnReport(Sample(), (surface, undo, original) =>
    {
        var names = ReportDesignerUndoTests.Items(surface).Where(item => item.Parent is BaseSection).Select(item => item.Name).ToArray();
        ReportDesignerUndoTests.Run(surface, StandardCommands.Delete, names);
        Assert.Empty(Save(surface).Descendants("BaseImageItem"));
        undo.Undo();
        Assert.Equal(Values(original), Values(Save(surface), like: original));
    });

    /// <summary>The designer has no tables, and no type for parameters. It must keep the section and the settings around them, too.</summary>
    [Fact]
    public void ItemsOfAnUnknownType_StayInTheFile()
    {
        var report = Sample();
        report.Descendants("Items").First().Add(XElement.Parse("<BaseTableItem><Name>Table1</Name><Items><BaseRowItem><Name>Row9</Name></BaseRowItem></Items></BaseTableItem>"));
        report.Descendants("ParameterCollection").Single().Add(XElement.Parse("<BasicParameter><ParameterName>Year</ParameterName></BasicParameter>"));
        OnReport(report, (surface, undo, original) => Assert.Equal(Values(original), Values(Save(surface), like: original)));
    }

    /// <summary>A font that this computer does not have is drawn with another one, but the report goes back to one that has it.</summary>
    [Fact]
    public void AFontThatIsNotInstalled_StaysInTheFile()
    {
        var report = Sample();
        foreach (var font in report.Descendants("BaseTextItem").Take(2).Select(item => item.Element("Font")!))
            font.Value = "No Such Font, 11pt, style=Bold";
        OnReport(report, (surface, undo, original) =>
        {
            Assert.Equal(Values(original), Values(Save(surface), like: original));
            var title = Item<BaseTextItem>(surface, original, "BaseTextItem");
            TypeDescriptor.GetProperties(title)["Font"]!.SetValue(title, new System.Drawing.Font(title.Font.FontFamily, 20));
            var fonts = Save(surface).Descendants("BaseTextItem").Select(item => item.Element("Font")!.Value).ToArray();
            Assert.Single(fonts, "No Such Font, 11pt, style=Bold");
            Assert.Contains(title.Font.Name + ", 20pt", fonts);
        });
    }

    /// <summary>A chosen picture is saved with its path from the report, and the designer and the preview find it there in a moved report.</summary>
    [Fact]
    public void ChosenPicture_IsFoundInAMovedReport()
    {
        var folder = Directory.CreateTempSubdirectory("ReportPicture");
        try
        {
            string first = Path.Combine(folder.FullName, "First"), second = Path.Combine(folder.FullName, "Second");
            string picture = Path.Combine(first, "Logos", "Red.png");
            Directory.CreateDirectory(Path.GetDirectoryName(picture)!);
            MainThread.Run(() =>
            {
                using var red = new System.Drawing.Bitmap(8, 4);
                using (var graphics = System.Drawing.Graphics.FromImage(red))
                    graphics.Clear(System.Drawing.Color.Red);
                red.Save(picture, System.Drawing.Imaging.ImageFormat.Png);
            });
            var report = Sample();
            XElement? saved = null;
            OnReport(report, (surface, undo, original) =>
            {
                surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single().FileName = Path.Combine(first, "Report.srd");
                var item = Item<BaseImageItem>(surface, original, "BaseImageItem");
                var before = Values(Save(surface), like: original);
                Assert.NotEqual(new System.Drawing.Size(8, 4), item.Image.Size);
                var host = (IDesignerHost)surface.GetService(typeof(IDesignerHost))!;
                ((Designer.ImageDesigner)host.GetDesigner(item)!).SetPicture(picture);
                Assert.Equal(new System.Drawing.Size(8, 4), item.Image.Size);
                undo.Undo();
                Assert.Equal(before, Values(Save(surface), like: original));
                undo.Redo();
                saved = Save(surface);
                Assert.Equal(Path.Combine("Logos", "Red.png"), saved.Descendants("BaseImageItem").First().Element("RelativeFileName")!.Value);
            });

            Directory.Move(first, second);
            Assert.Equal(new System.Drawing.Size(8, 4), Preview(saved!, Path.Combine(second, "Report.srd")).Size);
            File.WriteAllText(Path.Combine(second, "Logos", "Red.png"), "Not a picture");
            Assert.NotEqual(new System.Drawing.Size(8, 4), Preview(saved!, Path.Combine(second, "Report.srd")).Size);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Save As of a report that was moved with its picture before, so its full path leads nowhere.</summary>
    [Fact]
    public void ReportSavedElsewhere_FindsItsPicture()
    {
        var folder = Directory.CreateTempSubdirectory("ReportSaveAs");
        try
        {
            string deep = Path.Combine(folder.FullName, "sub", "deep", "Report.srd"), picture = Path.Combine(folder.FullName, "logo.png");
            using (var logo = new System.Drawing.Bitmap(8, 4))
                logo.Save(picture, System.Drawing.Imaging.ImageFormat.Png);
            var report = Sample();
            var image = report.Descendants("BaseImageItem").First();
            image.SetElementValue("ImageFileName", Path.Combine(folder.FullName, "Before", "logo.png"));
            image.SetElementValue("RelativeFileName", "logo.png");
            OnReport(report, (surface, undo, original) =>
            {
                var components = surface.ComponentContainer.Components;
                var settings = components.OfType<DesignableItems.ReportSettings>().Single();
                settings.FileName = Path.Combine(folder.FullName, "Report.srd");
                // Another name in the same folder needs no other paths, so the file can stay as it is.
                Assert.False(Views.DesignerView.MoveTo(Path.Combine(folder.FullName, "Copy.srd"), settings, components));
                Assert.True(Views.DesignerView.MoveTo(deep, settings, components));
                Assert.Equal(Path.Combine("..", "..", "logo.png"), Save(surface).Descendants("BaseImageItem").First().Element("RelativeFileName")!.Value);
                Assert.Equal(picture, Item<BaseImageItem>(surface, original, "BaseImageItem").AbsoluteFileName);
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>The library that prints the report reads the groups and the sorting from the file.</summary>
    [Fact]
    public void GroupsAndSorting_ReachThePrintedReport() => OnReport(Sample(), (surface, undo, original) =>
    {
        var settings = surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single();
        settings.GroupColumnsCollection.Clear();
        settings.GroupColumnsCollection.Add(new GroupColumn { ColumnName = "City", SortDirection = ListSortDirection.Descending });
        settings.SortColumnsCollection.Clear();
        settings.SortColumnsCollection.Add(new SortColumn { ColumnName = "Name" });
        var document = new XmlDocument();
        document.LoadXml(Save(surface).ToString());
        var printed = ((Reporting.Items.ReportModel)new Reporting.Xml.ModelLoader().Load(document.DocumentElement!)).ReportSettings;
        var group = Assert.IsType<Reporting.Items.GroupColumn>(Assert.Single(printed.GroupColumnsCollection));
        Assert.Equal(("City", ListSortDirection.Descending), (group.ColumnName, group.SortDirection));
        Assert.Equal("Name", Assert.IsType<Reporting.Items.SortColumn>(Assert.Single(printed.SortColumnsCollection)).ColumnName);
    });

    /// <summary>Two samples of SharpDevelop 4 with a parameter, which the library reads from what the designer writes.</summary>
    [Theory]
    [InlineData("NoConnectionReport", "Im a aaaaa Report")]
    [InlineData("Parameter_Aggregate", "Report with Parameter : aaaaa")]
    public void AReportWithAParameter_IsPrinted(string name, string expected) => OnReport(Sample(name), (surface, undo, original) =>
    {
        var document = new XmlDocument();
        document.LoadXml(Save(surface).ToString());
        var loader = new Reporting.Xml.ModelLoader();
        var model = (Reporting.Items.ReportModel)loader.Load(document.DocumentElement!);
        Assert.Empty(loader.SkippedElements);
        Assert.Equal(("p1", "aaaaa"), Assert.Single(model.ReportSettings.ParameterCollection) is var parameter ? (parameter.ParameterName, parameter.ParameterValue) : default);
        var (preview, pages) = ShowPreview(model);
        Assert.Equal(pages.Count, preview.Document.Pages.Count);
        Assert.Contains(expected, pages.SelectMany(page => Texts(page.ExportedItems)));
    });

    /// <summary>The designer, the file it writes, the preview and the PDF file have the same page. A landscape report has it turned in its file.</summary>
    [Theory]
    [InlineData("850, 1100", false, 850, 1100)]
    [InlineData("1100, 850", true, 1100, 850)]
    [InlineData("850, 1100", true, 1100, 850)]
    [InlineData("827, 520", false, 827, 520)]
    [InlineData(null, false, 827, 1169)]
    [InlineData(null, true, 1169, 827)]
    public void ThePageSize_IsThatOfTheReport(string? size, bool landscape, int width, int height)
    {
        var report = Sample("NoConnectionReport");
        report.Descendants("Landscape").Single().Value = landscape ? "True" : "False";
        if (size == null)
            report.Descendants("PageSize").Remove();
        else
            report.Descendants("PageSize").Single().Value = size;
        OnReport(report, (surface, undo, original) =>
        {
            var settings = surface.ComponentContainer.Components.OfType<DesignableItems.ReportSettings>().Single();
            Assert.Equal(new System.Drawing.Size(width, height), settings.PageSize);
            var saved = Save(surface);
            Assert.Equal($"{width}, {height}", saved.Descendants("PageSize").Single().Value);
            var document = new XmlDocument();
            foreach (var file in new[] { original.ToString(), saved.ToString() })
            {
                document.LoadXml(file);
                var (preview, pages) = ShowPreview((Reporting.Items.ReportModel)new Reporting.Xml.ModelLoader().Load(document.DocumentElement!));
                var page = preview.Document.Pages[0].GetPageRoot(false);
                Assert.Equal((width, height), ((int)page.Width, (int)page.Height));
                using var pdf = new MemoryStream();
                new Pdf.PdfExporter(pages).Run(pdf);
                using var printed = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(pdf.ToArray()), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                Assert.Equal((width * 72 / 100, height * 72 / 100), ((int)printed.Pages[0].Width.Point, (int)printed.Pages[0].Height.Point));
            }
            var turn = TypeDescriptor.GetProperties(settings)["Landscape"]!;
            turn.SetValue(settings, !landscape);
            if (landscape || height > width)
                Assert.Equal(new System.Drawing.Size(height, width), settings.PageSize);
            turn.SetValue(settings, landscape);
            if (landscape || height > width)
                Assert.Equal(new System.Drawing.Size(width, height), settings.PageSize);
        });
    }

    /// <summary>What the library does not know is left out and named, and the rest of the report is printed.</summary>
    [Fact]
    public void UnknownElements_AreLeftOut()
    {
        var report = Sample("NoConnectionReport");
        report.Descendants("Items").First().Add(XElement.Parse("<BaseTableItem><Name>Table1</Name></BaseTableItem>"));
        report.Descendants("ParameterCollection").Single().Add(XElement.Parse("<SqlParameter><ParameterName>Year</ParameterName></SqlParameter>"));
        var document = new XmlDocument();
        document.LoadXml(report.ToString());
        var loader = new Reporting.Xml.ModelLoader();
        var model = (Reporting.Items.ReportModel)loader.Load(document.DocumentElement!);
        Assert.Equal(["BaseTableItem", "SqlParameter"], loader.SkippedElements);
        Assert.Equal(5, model.SectionCollection.Count);
        document.LoadXml("<Project />");
        Assert.Contains("<Project>", Assert.Throws<XmlException>(() => new Reporting.Xml.ModelLoader().Load(document.DocumentElement!)).Message);
    }

    /// <summary>What the preview tab does.</summary>
    static (Reporting.WpfReportViewer.PreviewViewModel, System.Collections.ObjectModel.Collection<Reporting.PageBuilder.ExportColumns.ExportPage>) ShowPreview(Reporting.Items.ReportModel model)
    {
        var factory = new ReportingFactory();
        var creator = model.ReportSettings.DataModel == Reporting.Globals.PushPullModel.FormSheet ? factory.ReportCreator(model) : factory.ReportCreator(model, Views.PreviewData.Sample(model).DefaultView);
        creator.BuildExportList();
        return (new(factory.ReportModel.ReportSettings, creator.Pages), creator.Pages);
    }

    static IEnumerable<string> Texts(IEnumerable<Reporting.Interfaces.Export.IExportColumn> items)
        => items.SelectMany(item => item is Reporting.Interfaces.Export.IExportContainer container ? Texts(container.ExportedItems) : item is Reporting.PageBuilder.ExportColumns.IExportText text ? [text.Text] : []);

    /// <summary>The first picture of the report in the preview.</summary>
    static System.Drawing.Image Preview(XElement report, string fileName)
    {
        System.Drawing.Image? image = null;
        MainThread.Run(() =>
        {
            var document = new XmlDocument();
            document.LoadXml(report.ToString());
            var model = (Reporting.Items.ReportModel)new Reporting.Xml.ModelLoader().Load(document.DocumentElement!);
            model.ReportSettings.FileName = fileName;
            var factory = new ReportingFactory();
            factory.ReportCreator(model);
            image = model.SectionCollection.SelectMany(section => section.Items).OfType<Reporting.Items.BaseImageItem>().First().Image;
        });
        return image!;
    }

    static T Item<T>(DesignSurface surface, XElement report, string element) where T : AbstractItem
        => ReportDesignerUndoTests.Items(surface).OfType<T>().Single(item => item.Name == report.Descendants(element).First().Element("Name")!.Value);

    static XElement Save(DesignSurface surface)
        => XElement.Parse(DesignerGenerator.Write(((IDesignerHost)surface.GetService(typeof(IDesignerHost))!).Container).ToString().TrimStart('\uFEFF'));

    /// <summary>
    /// Every value with its place, sorted, since the designer writes in its own order. With <paramref name="like"/> without the properties that
    /// this report does not have: the designer adds some with their defaults. An empty value is the same as none.
    /// </summary>
    static string[] Values(XElement report, XElement? like = null)
    {
        var known = like?.Descendants().Select(Place).ToHashSet();
        return report.Descendants().Where(element => !element.HasElements && element.Value.Trim() != "" && known?.Contains(Place(element)) != false)
            .Select(element => Place(element) + " = " + element.Value.Trim()).Order(StringComparer.Ordinal).ToArray();
    }

    static string Place(XElement element) => string.Join('/', element.AncestorsAndSelf().Reverse().Select(part => part.Name + " " + part.Element("Name")?.Value));

    internal static XElement Sample(string name = "EventLog", [CallerFilePath] string path = "") => XElement.Load(Path.Combine(Path.GetDirectoryName(path)!, "Samples", name + ".srd"));

    static void OnReport(XElement report, Action<DesignSurface, ReportDesignerUndoEngine, XElement> test)
        => ReportDesignerUndoTests.OnSurface((surface, undo) => test(surface, undo, report), loader: new Loader(report));

    sealed class Loader(XElement report) : BasicDesignerLoader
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
            var document = new XmlDocument();
            document.LoadXml(report.ToString());
            new ReportDefinitionDeserializer().CreateModelFromXml(document.DocumentElement, LoaderHost);
        }
    }
}
