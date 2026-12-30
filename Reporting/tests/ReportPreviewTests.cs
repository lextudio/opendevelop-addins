using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using ICSharpCode.Reporting.Factories;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reporting.PageBuilder.ExportColumns;
using ICSharpCode.Reporting.WpfReportViewer;
using ICSharpCode.Reporting.Xml;
using Xunit;
using Point = System.Windows.Point;

namespace ICSharpCode.Reporting.Addin.Tests;

public sealed class ReportPreviewTests
{
    /// <summary>The designer writes the background a section has from it as the system color Window.</summary>
    [Theory]
    [InlineData("Window", "#FFFFFFFF")]
    [InlineData("10, 20, 30", "#FF0A141E")]
    [InlineData("Red", "#FFFF0000")]
    public void Section_HasItsBackground(string written, string shown) => MainThread.Run(() =>
    {
        var report = new XmlDocument();
        report.LoadXml("<ReportModel><ReportSettings><ReportSettings><ReportName>Report1</ReportName></ReportSettings></ReportSettings><SectionCollection>"
            + string.Concat(new[] { "ReportHeader", "ReportPageHeader", "ReportDetail", "ReportPageFooter", "ReportFooter" }.Select(name =>
                $"<BaseSection><Location>50, 60</Location><Size>727, 100</Size><BackColor>{written}</BackColor><Name>{name}</Name><Items /></BaseSection>"))
            + "</SectionCollection></ReportModel>");
        var (page, _) = Show(report);
        var sections = page.Children.OfType<Canvas>().ToList();
        Assert.NotEmpty(sections);
        Assert.All(sections, section => Assert.Equal(shown, ((SolidColorBrush)section.Background).Color.ToString()));
    });

    /// <summary>The preview and the PDF file draw a line between its two ends, as the designer does.</summary>
    [Theory]
    [InlineData(5, 5)]
    [InlineData(5, 35)]
    [InlineData(35, 5)]
    public void Line_GoesFromOneEndToTheOther(int fromY, int toY) => MainThread.Run(() =>
    {
        var (page, pages) = Show(WithItem($"<BaseLineItem><Location>100, 20</Location><Size>200, 40</Size><FromPoint>10, {fromY}</FromPoint><ToPoint>190, {toY}</ToPoint><Name>Line1</Name></BaseLineItem>"));
        var line = Assert.IsType<LineGeometry>(Assert.Single(Drawings(page).OfType<GeometryDrawing>()).Geometry);
        Assert.Equal((new Point(110, 20 + fromY), new Point(290, 20 + toY)), (line.StartPoint, line.EndPoint));

        using var file = new MemoryStream();
        var pdf = new Pdf.PdfExporter(pages);
        pdf.Run(file);
        string content = Encoding.ASCII.GetString(PdfSharp.Pdf.IO.PdfReader.Open(file, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import).Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue);
        var ends = Regex.Match(content, @"([\d.]+) ([\d.]+) m\s+([\d.]+) ([\d.]+) l");
        Assert.True(ends.Success, content);
        double Number(int group) => double.Parse(ends.Groups[group].Value, CultureInfo.InvariantCulture);
        Assert.InRange(Number(3) - Number(1), 128, 131);
        // The y axis of the file goes up or down; only the slope counts.
        Assert.InRange(Math.Abs(Number(4) - Number(2)), Math.Abs(toY - fromY) * 0.72 - 1, Math.Abs(toY - fromY) * 0.72 + 1);
        Assert.Equal(fromY == toY, Number(4) == Number(2));
    });

    /// <summary>The fonts in the PDF file: the installed one, one with the characters that it does not have, and one for a font that is not installed.</summary>
    [Fact]
    public void PdfFile_HasTheFontsOfTheTexts() => MainThread.Run(() =>
    {
        string Text(string name, string font, string text, int y) =>
            $"<BaseTextItem><Location>100, {y}</Location><Size>200, 20</Size><Font>{font}</Font><Text>{text}</Text><Name>{name}</Name></BaseTextItem>";
        var (_, pages) = Show(WithItem(Text("A", "Arial, 12pt, style=Bold", "Bold text", 5) + Text("B", "Arial, 12pt", "\u62A5\u8868", 30) + Text("C", "No Such Font, 12pt", "Plain text", 60)));
        using var file = new MemoryStream();
        new Pdf.PdfExporter(pages).Run(file);
        file.Position = 0;
        var page = PdfSharp.Pdf.IO.PdfReader.Open(file, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import).Pages[0];
        Assert.InRange(page.Height.Point, 840, 843);
        var names = page.Resources.Elements.GetDictionary("/Font")!.Elements.Values
            .Select(font => ((PdfSharp.Pdf.PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)font!).Value).Elements.GetName("/BaseFont")).ToList();
        Assert.True(names.Count >= 3, string.Join(' ', names));
        Assert.Contains(names, name => name.Contains("Bold"));
    });

    /// <summary>A long Chinese text, which has no blanks, goes on in the next line. No line begins with a full stop.</summary>
    [Theory]
    [InlineData("\u62A5\u8868\u4E2D\u7684\u4E2D\u6587\u5F88\u957F\uFF0C\u9700\u8981\u6362\u884C\u3002\u5426\u5219\u5C31\u4F1A\u8D85\u51FA\u9875\u9762\u7684\u8FB9\u7F18\u3002")]
    [InlineData("\u4F7F\u7528 OpenDevelop \u6253\u5370\u62A5\u8868\u65F6\u4E2D\u82F1\u6587\u6DF7\u6392\u7684\u6587\u5B57\u4E5F\u8981 wrap \u5230\u4E0B\u4E00\u884C\u3002")]
    public void PdfFile_BreaksLongChineseLines(string text) => MainThread.Run(() =>
    {
        var (_, pages) = Show(WithItem($"<BaseTextItem><Location>100, 5</Location><Size>120, 90</Size><Font>Arial, 12pt</Font><Text>{text}</Text><Name>A</Name></BaseTextItem>"));
        using var file = new MemoryStream();
        new Pdf.PdfExporter(pages).Run(file);
        file.Position = 0;
        var content = PdfSharp.Pdf.Content.ContentReader.ReadContent(PdfSharp.Pdf.IO.PdfReader.Open(file, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import).Pages[0]);
        Assert.True(Shown(content) >= 3, content.ToString());

        const double width = 86.4;
        var font = new PdfSharp.Drawing.XFont(Pdf.PdfFontResolver.FamilyFor("Arial", false, false, text), 12);
        var lines = Pdf.PdfHelper.BreakLines(text, font, width).Split('\n');
        Assert.Equal(text.Replace(" ", ""), string.Concat(lines).Replace(" ", ""));
        using var graphics = PdfSharp.Drawing.XGraphics.CreateMeasureContext(new(width, width), PdfSharp.Drawing.XGraphicsUnit.Point, PdfSharp.Drawing.XPageDirection.Downwards);
        Assert.All(lines, line => Assert.InRange(graphics.MeasureString(line, font).Width, 1, width));
        Assert.DoesNotContain(lines, line => line[0] is '\u3002' or '\uFF0C');

        static int Shown(PdfSharp.Pdf.Content.Objects.CSequence sequence)
            => sequence.Sum(item => item is PdfSharp.Pdf.Content.Objects.COperator { Name: "Tj" or "TJ" } ? 1 : item is PdfSharp.Pdf.Content.Objects.CSequence inner ? Shown(inner) : 0);
    });

    /// <summary>Reports of SharpDevelop 4 have no TextAlignment.</summary>
    [Theory]
    [InlineData("<ContentAlignment>TopCenter</ContentAlignment>", System.Windows.TextAlignment.Center)]
    [InlineData("<ContentAlignment>MiddleRight</ContentAlignment>", System.Windows.TextAlignment.Right)]
    [InlineData("<ContentAlignment>TopCenter</ContentAlignment><TextAlignment>Right</TextAlignment>", System.Windows.TextAlignment.Right)]
    [InlineData("", System.Windows.TextAlignment.Left)]
    public void Text_HasTheSideOfItsContentAlignment(string written, System.Windows.TextAlignment shown) => MainThread.Run(() =>
    {
        const string text = "<Location>100, 20</Location><Size>200, 20</Size><Font>Arial, 12pt</Font><Text>Title</Text><Name>Text1</Name>";
        var (_, pages) = Show(WithItem($"<BaseTextItem>{text}{written}</BaseTextItem>"));
        var column = Assert.Single(pages[0].ExportedItems.OfType<PageBuilder.ExportColumns.ExportContainer>().SelectMany(section => section.ExportedItems).OfType<PageBuilder.ExportColumns.ExportText>());
        Assert.Equal(shown, column.TextAlignment);
    });

    /// <summary>A text of one and of two lines, in an item of 100 pixels: at the top, in the middle and at the bottom, in the preview and in the PDF alike.</summary>
    [Theory]
    [InlineData("Title")]
    [InlineData("Several words that need more than one line here")]
    public void Text_HasTheHeightOfItsContentAlignment(string text) => MainThread.Run(() =>
    {
        (double Preview, double Pdf) Top(string alignment)
        {
            var (page, pages) = Show(WithItem($"<BaseTextItem><Location>100, 5</Location><Size>200, 100</Size><Font>Arial, 12pt</Font><Text>{text}</Text><ContentAlignment>{alignment}</ContentAlignment><Name>Text1</Name></BaseTextItem>"));
            using var file = new MemoryStream();
            new Pdf.PdfExporter(pages).Run(file);
            file.Position = 0;
            var content = Encoding.ASCII.GetString(PdfSharp.Pdf.IO.PdfReader.Open(file, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import).Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue);
            // The first line of the page's text, from the top; a page has 72 points for 96 pixels.
            var first = Regex.Match(content, @"[\d.-]+ ([\d.-]+) Td");
            Assert.True(first.Success, content);
            return (Drawings(page).Min(drawing => drawing.Bounds.Top), -double.Parse(first.Groups[1].Value, CultureInfo.InvariantCulture) * 96 / 72);
        }


        var top = Top("TopLeft");
        var middle = Top("MiddleLeft");
        var bottom = Top("BottomLeft");
        // One line leaves about 80 pixels free, two or three about 45 to 65.
        Assert.InRange(bottom.Preview - top.Preview, 35, 90);
        Assert.InRange(bottom.Pdf - top.Pdf, 35, 90);
        Assert.Equal((bottom.Preview - top.Preview) / 2, middle.Preview - top.Preview, 1.0);
        Assert.Equal((bottom.Pdf - top.Pdf) / 2, middle.Pdf - top.Pdf, 1.0);
    });

    /// <summary>The background covers the item around a text in the middle; a text that is higher than its item begins at the top.</summary>
    [Fact]
    public void MiddleText_StaysInsideItsItem() => MainThread.Run(() =>
    {
        var (page, _) = Show(WithItem("<BaseTextItem><Location>100, 5</Location><Size>200, 80</Size><Font>Arial, 12pt</Font><Text>Title</Text><BackColor>Red</BackColor><ContentAlignment>MiddleLeft</ContentAlignment><Name>Text1</Name></BaseTextItem>"));
        var background = Assert.Single(Drawings(page).OfType<GeometryDrawing>()).Bounds;
        Assert.Equal((5.0, 80.0), (background.Top, background.Height));

        (page, _) = Show(WithItem("<BaseTextItem><Location>100, 5</Location><Size>200, 10</Size><Font>Arial, 12pt</Font><Text>Title</Text><ContentAlignment>BottomLeft</ContentAlignment><Name>Text1</Name></BaseTextItem>"));
        Assert.All(Drawings(page), drawing => Assert.True(drawing.Bounds.Top >= 5, drawing.Bounds.ToString()));
    });

    [Fact]
    public void Designer_MovesTheTextDown() => MainThread.Run(() =>
    {
        using var item = new DesignableItems.BaseTextItem { Size = new System.Drawing.Size(100, 80), Text = "Title" };
        int FirstInk()
        {
            using var bitmap = new System.Drawing.Bitmap(100, 80);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                item.Draw(graphics);
            return Enumerable.Range(3, 74).First(y => Enumerable.Range(3, 60).Any(x => bitmap.GetPixel(x, y).GetBrightness() < 0.5));
        }
        int top = FirstInk();
        item.ContentAlignment = System.Drawing.ContentAlignment.MiddleLeft;
        int middle = FirstInk();
        item.ContentAlignment = System.Drawing.ContentAlignment.BottomLeft;
        int bottom = FirstInk();
        Assert.InRange(middle - top, 15, 45);
        Assert.InRange(bottom - middle, 15, 45);
    });

    /// <summary>The designer draws a centered text away from the left edge.</summary>
    [Fact]
    public void Designer_CentersTheText() => MainThread.Run(() =>
    {
        using var item = new DesignableItems.BaseTextItem { Size = new System.Drawing.Size(200, 20), Text = "Title" };
        bool HasInkAtTheLeft()
        {
            using var bitmap = new System.Drawing.Bitmap(200, 20);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                item.Draw(graphics);
            return Enumerable.Range(3, 40).Any(x => Enumerable.Range(3, 14).Any(y => bitmap.GetPixel(x, y).GetBrightness() < 0.5));
        }
        Assert.True(HasInkAtTheLeft());
        item.ContentAlignment = System.Drawing.ContentAlignment.TopCenter;
        Assert.False(HasInkAtTheLeft());
    });

    [Fact]
    public void TransparentPicture_StaysTransparent() => MainThread.Run(() =>
    {
        var (page, _) = Show(WithItem("<BaseImageItem><Location>100, 20</Location><Size>200, 40</Size><Name>Image1</Name></BaseImageItem>"));
        var source = Assert.IsAssignableFrom<BitmapSource>(Assert.Single(Drawings(page).OfType<ImageDrawing>()).ImageSource);
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, source.PixelWidth * 4, 0);
        // The corner is outside the frame of the placeholder; the frame itself is black.
        Assert.Equal(0, pixels[3]);
        Assert.Equal(255, pixels[(source.PixelWidth * 10 + 1) * 4 + 3]);
    });

    /// <summary>The right-click menu is that of the document viewer, whose own commands stay.</summary>
    [Fact]
    public void AddedMenuItem_IsInTheMenuOfThePages() => MainThread.Run(() =>
    {
        var viewer = new WpfReportViewer.WpfReportViewer();
        var item = new System.Windows.Controls.MenuItem { Header = "PDF" };
        viewer.AddMenuItem(item);
        viewer.Measure(new System.Windows.Size(600, 400));
        viewer.Arrange(new Rect(0, 0, 600, 400));
        var menu = ((DocumentViewer)viewer.FindName("DocumentViewer")).ContextMenu;
        Assert.Equal(["Copy", "Find", "IncreaseZoom", "DecreaseZoom"], menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(entry => entry.Command).OfType<System.Windows.Input.RoutedCommand>().Select(command => command.Name));
        Assert.Same(item, menu.Items[^1]);
    });

    static XmlDocument WithItem(string item)
    {
        var report = new XmlDocument();
        report.LoadXml("<ReportModel><ReportSettings><ReportSettings><ReportName>Report1</ReportName></ReportSettings></ReportSettings><SectionCollection>"
            + string.Concat(new[] { "ReportHeader", "ReportPageHeader", "ReportDetail", "ReportPageFooter", "ReportFooter" }.Select(name =>
                $"<BaseSection><Location>50, 60</Location><Size>727, 100</Size><Name>{name}</Name><Items>{(name == "ReportHeader" ? item : "")}</Items></BaseSection>"))
            + "</SectionCollection></ReportModel>");
        return report;
    }

    static (FixedPage Page, Collection<ExportPage> Pages) Show(XmlDocument report)
    {
        var factory = new ReportingFactory();
        var creator = factory.ReportCreator((ReportModel)new ModelLoader().Load(report.DocumentElement!));
        creator.BuildExportList();
        return (new PreviewViewModel(factory.ReportModel.ReportSettings, creator.Pages).Document.Pages[0].GetPageRoot(false), creator.Pages);
    }

    static IEnumerable<Drawing> Drawings(DependencyObject parent)
        => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(index => VisualTreeHelper.GetChild(parent, index))
            .SelectMany(child => (child is DrawingVisual visual ? VisualTreeHelper.GetDrawing(visual)?.Children.AsEnumerable() ?? [] : []).Concat(Drawings(child)));
}
