using System.Drawing;
using System.Xml;
using ICSharpCode.Reporting.Interfaces.Export;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reporting.PageBuilder;
using ICSharpCode.Reporting.PageBuilder.ExportColumns;
using ICSharpCode.Reporting.Xml;
using Xunit;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>The pages of a report with groups or sorting, made from a list as a program does it.</summary>
public sealed class ReportGroupingTests
{
    public sealed record Sale(string? City, string Name, int Amount);

    static readonly Sale[] sales = [
        new("Rome", "Bruno", 3), new("Berlin", "Dora", 1), new("Rome", "anna", 5), new("Berlin", "Carl", 1), new("Berlin", "Emil", 2)
    ];

    internal const string Header = "<GroupHeader><Location>10, 20</Location><Size>400, 30</Size><Items>"
        + "<BaseDataItem><Location>5, 4</Location><Size>100, 20</Size><ColumnName>City</ColumnName><Name>City1</Name></BaseDataItem>"
        + "<BaseTextItem><Location>200, 4</Location><Size>100, 20</Size><Text>= sum('Amount')</Text><Name>Sum1</Name></BaseTextItem>"
        + "</Items>{0}<Name>GroupHeader1</Name></GroupHeader>";
    internal const string Row = "<BaseDataItem><Location>40, 56</Location><Size>100, 20</Size><ColumnName>Name</ColumnName><Name>Name1</Name></BaseDataItem>";

    [Fact]
    public void EachGroup_HasItsHeaderAndItsRows() => MainThread.Run(()
        => Assert.Equal(["Berlin 4", "Dora", "Carl", "Emil", "Rome 8", "Bruno", "anna"], Lines(Pages(Group("City"), "", Header + Row, sales))));

    [Fact]
    public void Groups_FollowTheDirectionAndTheFurtherColumns() => MainThread.Run(() =>
    {
        Assert.Equal(["Rome 8", "Bruno", "anna", "Berlin 4", "Dora", "Carl", "Emil"], Lines(Pages(Group("City", "Descending"), "", Header + Row, sales)));
        Assert.Equal(["Berlin 4", "Carl", "Dora", "Emil", "Rome 8", "anna", "Bruno"], Lines(Pages(Group("City") + Group("Name"), "", Header + Row, sales)));
    });

    [Fact]
    public void SortColumns_OrderTheRowsInAGroup() => MainThread.Run(() =>
    {
        Assert.Equal(["Berlin 4", "Emil", "Dora", "Carl", "Rome 8", "Bruno", "anna"], Lines(Pages(Group("City"), Sort("Name", "Descending"), Header + Row, sales)));
        // A sort column that is the group's column, too, leaves the groups in their own order.
        Assert.Equal(["Rome 8", "anna", "Bruno", "Berlin 4", "Carl", "Dora", "Emil"], Lines(Pages(Group("City", "Descending"), Sort("City") + Sort("Name"), Header + Row, sales)));
    });

    /// <summary>Texts, rows and lines in the detail section belong to every row, where they are in the designer.</summary>
    [Fact]
    public void Row_HasAllItsItems() => MainThread.Run(() =>
    {
        const string row = "<BaseRowItem><Location>30, 60</Location><Size>300, 40</Size><Items>"
            + "<BaseTextItem><Location>5, 2</Location><Size>50, 20</Size><Text>Name:</Text><Name>Text1</Name></BaseTextItem>"
            + "<BaseDataItem><Location>60, 12</Location><Size>100, 20</Size><ColumnName>Name</ColumnName><Name>Name1</Name></BaseDataItem></Items><Name>Row1</Name></BaseRowItem>";
        var pages = Pages(Group("City"), "", Header + row, sales);
        Assert.Equal(["Berlin 4", "Name: Dora", "Name: Carl", "Name: Emil", "Rome 8", "Name: Bruno", "Name: anna"], Lines(pages));
        var texts = Texts(pages[0]).Where(item => item.Text is "Name:" or "Dora").ToList();
        Assert.Equal(new Size(55, 10), new Size(texts[1].Location.X - texts[0].Location.X, texts[1].Location.Y - texts[0].Location.Y));
    });

    /// <summary>A picture and a line in a row are beside the row's text in the PDF file, too.</summary>
    [Fact]
    public void PdfFile_HasThePictureAndTheLineOfARow() => MainThread.Run(() =>
    {
        const string row = "<BaseRowItem><Location>30, 10</Location><Size>300, 40</Size><Items>"
            + "<BaseImageItem><Location>100, 10</Location><Size>50, 20</Size><Name>Image1</Name></BaseImageItem>"
            + "<BaseLineItem><Location>100, 10</Location><Size>50, 5</Size><FromPoint>0, 0</FromPoint><ToPoint>50, 0</ToPoint><Name>Line1</Name></BaseLineItem></Items><Name>Row1</Name></BaseRowItem>";
        var pages = Pages("", "", row, sales[..2]);
        using var file = new System.IO.MemoryStream();
        new Pdf.PdfExporter(new System.Collections.ObjectModel.Collection<ExportPage>(pages)).Run(file);
        string content = System.Text.Encoding.ASCII.GetString(PdfSharp.Pdf.IO.PdfReader.Open(file, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import).Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue);
        double[] Numbers(System.Text.RegularExpressions.Match match) => match.Groups.Values.Skip(1).Select(group => double.Parse(group.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var pictures = System.Text.RegularExpressions.Regex.Matches(content, @"([\d.]+) 0 0 -?([\d.]+) ([\d.]+) ([\d.]+) cm\s+/\S+ Do").Select(Numbers).ToList();
        var lines = System.Text.RegularExpressions.Regex.Matches(content, @"([\d.]+) ([\d.]+) m\s+([\d.]+) ([\d.]+) l").Select(Numbers).ToList();
        Assert.True(pictures.Count == 2 && lines.Count == 2, content);
        // The section is at 50, the row at 30, both items at 100, in hundredths of an inch.
        Assert.All(pictures, picture => Assert.InRange(picture[2], 129, 130.5));
        Assert.All(lines, line => Assert.InRange(line[0], 129, 130.5));
        Assert.NotEqual(pictures[0][3], pictures[1][3]);
    });

    [Fact]
    public void GroupWithoutAHeader_PrintsItsRows() => MainThread.Run(()
        => Assert.Equal(["Dora", "Carl", "Emil", "Bruno", "anna"], Lines(Pages(Group("City"), "", Row, sales))));

    [Fact]
    public void HeaderWithoutRows_PrintsTheGroups() => MainThread.Run(()
        => Assert.Equal(["Berlin 4", "Rome 8"], Lines(Pages(Group("City"), "", Header, sales))));

    /// <summary>Every row is there once and nothing is below the end of the detail area or upon another row.</summary>
    [Fact]
    public void LongGroup_GoesOnOnTheNextPage() => MainThread.Run(() =>
    {
        var many = Enumerable.Range(0, 200).Select(index => new Sale(index < 120 ? "Berlin" : "Rome", "N" + index, 1)).ToList();
        var pages = Pages(Group("City"), "", Header + Row, many);
        Assert.Equal(new[] { "Berlin 120" }.Concat(many.Take(120).Select(sale => sale.Name)).Append("Rome 80").Concat(many.Skip(120).Select(sale => sale.Name)), Lines(pages));
        Assert.InRange(pages.Count, 5, 8);
        Assert.All(pages, page => {
            var rows = Texts(page).Where(item => item.Text.StartsWith('N')).Select(item => item.Location.Y).ToList();
            Assert.All(rows.Zip(rows.Skip(1)), pair => Assert.True(pair.Second >= pair.First + 20));
            Assert.All(rows, y => Assert.InRange(y, 50, 1169 - 50 - 60 - 20));
        });
    });

    /// <summary>The footer of the report is there once, on the last page. Without room below the rows it gets a page of its own.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("City")]
    public void ReportFooter_DoesNotCoverTheRows(string group) => MainThread.Run(() =>
    {
        const string footer = "<BaseTextItem><Location>10, 4</Location><Size>100, 20</Size><Text>End</Text><Name>Text9</Name></BaseTextItem>";
        var covered = new List<int>();
        bool own = false;
        for (int count = 1; count <= 45; count++) {
            var many = Enumerable.Range(0, count).Select(index => new Sale("Berlin", "N" + index, 1)).ToList();
            var pages = Pages(group == "" ? "" : Group(group), "", (group == "" ? "" : Header) + Row, many, footer);
            Assert.Equal(count, pages.SelectMany(Texts).Count(item => item.Text.StartsWith('N')));
            Assert.Single(pages.SelectMany(Texts), item => item.Text == "End");
            int end = Texts(pages[^1]).Single(item => item.Text == "End").Location.Y;
            if (Texts(pages[^1]).Any(item => item.Text.StartsWith('N') && item.Location.Y + 20 > end))
                covered.Add(count);
            own |= Texts(pages[^1]).Count == 1;
        }
        Assert.Empty(covered);
        Assert.True(own);
    });

    [Fact]
    public void PageBreakOnGroupChange_StartsAPage() => MainThread.Run(() =>
    {
        var pages = Pages(Group("City"), "", string.Format(Header, "<PageBreakOnGroupChange>True</PageBreakOnGroupChange>") + Row, sales);
        Assert.Equal(["Berlin 4", "Dora", "Carl", "Emil"], Lines(pages.Take(1)));
        Assert.Equal(["Rome 8", "Bruno", "anna"], Lines(pages.Skip(1)));
        Assert.Equal(2, pages.Count);
    });

    [Fact]
    public void Sorting_TakesAllColumnsAndTheirDirections() => MainThread.Run(() =>
    {
        Assert.Equal(["anna", "Bruno", "Carl", "Dora", "Emil"], Lines(Pages("", Sort("Name"), Row, sales)));
        Assert.Equal(["Emil", "Dora", "Carl", "Bruno", "anna"], Lines(Pages("", Sort("Name", "Descending"), Row, sales)));
        Assert.Equal(["anna", "Bruno", "Emil", "Carl", "Dora"], Lines(Pages("", Sort("Amount", "Descending") + Sort("Name"), Row, sales)));
    });

    [Fact]
    public void MissingValues_ComeFirst() => MainThread.Run(()
        => Assert.Equal([" 7", "Fritz", "Berlin 4", "Dora", "Carl", "Emil", "Rome 8", "Bruno", "anna"], Lines(Pages(Group("City"), "", Header + Row, new List<Sale>(sales) { new(null, "Fritz", 7) }))));

    [Fact]
    public void ColumnThatTheListDoesNotHave_IsNamed() => MainThread.Run(()
        => Assert.Contains("'Country'", Assert.Throws<InvalidOperationException>(() => Pages(Group("Country"), "", Header + Row, sales)).Message));

    internal static string Group(string column, string direction = "Ascending") => $"<GroupColumn><SortDirection>{direction}</SortDirection><ColumnName>{column}</ColumnName></GroupColumn>";

    static string Sort(string column, string direction = "Ascending") => $"<SortColumn><SortDirection>{direction}</SortDirection><ColumnName>{column}</ColumnName></SortColumn>";

    internal static IList<ExportPage> Pages(string groups, string sorting, string detail, System.Collections.IEnumerable list, string footer = "")
    {
        var builder = new DataPageBuilder(Model(groups, sorting, detail, footer), list);
        builder.BuildExportList();
        return builder.Pages;
    }

    internal static ReportModel Model(string groups, string sorting, string detail, string footer = "")
    {
        var report = new XmlDocument();
        report.LoadXml("<ReportModel><ReportSettings><ReportSettings><ReportName>Report1</ReportName><PageSize>827, 1169</PageSize>"
            + "<TopMargin>50</TopMargin><BottomMargin>50</BottomMargin><LeftMargin>50</LeftMargin><RightMargin>50</RightMargin>"
            + $"<SortColumnsCollection>{sorting}</SortColumnsCollection><GroupColumnsCollection>{groups}</GroupColumnsCollection></ReportSettings></ReportSettings><SectionCollection>"
            + string.Concat(new[] { "ReportHeader", "ReportPageHeader", "ReportDetail", "ReportPageFooter", "ReportFooter" }.Select(name =>
                $"<BaseSection><Location>50, 60</Location><Size>727, {(name == "ReportDetail" ? 100 : name == "ReportFooter" ? 120 : 60)}</Size><Name>{name}</Name><Items>{(name == "ReportDetail" ? detail.Replace("{0}", "") : name == "ReportFooter" ? footer : "")}</Items></BaseSection>"))
            + "</SectionCollection></ReportModel>");
        return (ReportModel)new ModelLoader().Load(report.DocumentElement!);
    }

    /// <summary>The texts of the pages from top to bottom, those of a group's header or a row in one line.</summary>
    internal static List<string> Lines(IEnumerable<ExportPage> pages) => pages.SelectMany(page => Texts(page).Where(item => item.Text != "Name:")
        .GroupBy(item => item.Location.Y).Select(line => (Texts(page).Any(item => item.Text == "Name:") && line.Count() == 1 ? "Name: " : "") + string.Join(' ', line.Select(item => item.Text)))).ToList();

    /// <summary>The texts of a page with their places on it.</summary>
    static List<(string Text, Point Location)> Texts(ExportPage page) => page.ExportedItems.SelectMany(item => Texts(item, Point.Empty))
        .OrderBy(item => item.Location.Y).ThenBy(item => item.Location.X).ToList();

    static IEnumerable<(string Text, Point Location)> Texts(IExportColumn item, Point origin)
    {
        var location = new Point(origin.X + item.Location.X, origin.Y + item.Location.Y);
        return item is IExportContainer container ? container.ExportedItems.SelectMany(child => Texts(child, location))
            : item is ExportText text ? [(text.Text, location)] : [];
    }
}
