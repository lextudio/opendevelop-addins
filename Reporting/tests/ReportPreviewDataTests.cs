using System.Data;
using System.IO;
using ICSharpCode.Reporting.Addin.Views;
using Xunit;
using static ICSharpCode.Reporting.Addin.Tests.ReportGroupingTests;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>The rows that the preview of a report with data shows, and tables as the rows of a program.</summary>
public sealed class ReportPreviewDataTests
{
    static readonly string groups = Group("City");

    /// <summary>Three groups with ten rows each, and a number to sum although the report does not say its type.</summary>
    [Fact]
    public void SampleRows_FillTheGroups() => MainThread.Run(() =>
    {
        var rows = PreviewData.Sample(Model(groups, "", Header + Row));
        Assert.Equal(typeof(decimal), rows.Columns["amount"]!.DataType);
        var lines = Lines(Pages(groups, "", Header + Row, rows.DefaultView));
        Assert.Equal(33, lines.Count);
        var sums = rows.Rows.Cast<DataRow>().GroupBy(row => (string)row["City"]).Select(group => group.Key + " " + group.Sum(row => (decimal)row["Amount"]));
        Assert.Equal(sums, lines.Where(line => line.StartsWith("City")));
        Assert.Equal(["Name 1", "Name 4"], lines.Skip(1).Take(2));
    });

    [Theory]
    [InlineData("System.DateTime", typeof(DateTime))]
    [InlineData("System.TimeSpan", typeof(TimeSpan))]
    [InlineData("System.Int32", typeof(int))]
    [InlineData("System.String", typeof(string))]
    [InlineData("My.Own", typeof(string))]
    public void SampleValues_HaveTheTypeOfTheColumn(string written, Type type) => MainThread.Run(() =>
    {
        var rows = PreviewData.Sample(Model("", "", Row.Replace("<Name>", $"<DataType>{written}</DataType><Name>")));
        Assert.Equal((type, PreviewData.SampleRows), (rows.Columns["Name"]!.DataType, rows.Rows.Count));
        Assert.All(rows.Rows.Cast<DataRow>(), row => Assert.IsType(type, row["Name"]));
    });

    [Theory]
    [InlineData("a.csv", "City;Name;Amount\nRome;\"Bruno; jr.\";3\nBerlin;Dora;1.5\nRome;anna;\n")]
    [InlineData("a.csv", "city,name,amount\nRome,Bruno; jr.,3\nBerlin,Dora,1.5\nRome,anna,\n")]
    [InlineData("a.json", """[{"City":"Rome","Name":"Bruno; jr.","Amount":3},{"City":"Berlin","Name":"Dora","Amount":1.5},{"City":"Rome","Name":"anna","Amount":null}]""")]
    [InlineData("a.json", """{"count":3,"rows":[{"City":"Rome","Name":"Bruno; jr.","Amount":"3"},{"City":"Berlin","Name":"Dora","Amount":1.5},{"City":"Rome","Name":"anna"}]}""")]
    public void RowsOfAFile_AreThoseOfTheReport(string name, string content) => MainThread.Run(() =>
    {
        var rows = Load(name, content, Header + Row, out var missing);
        Assert.Empty(missing);
        Assert.Equal(["Berlin " + 1.5, "Dora", "Rome 3", "Bruno; jr.", "anna"], Lines(Pages(groups, "", Header + Row, rows.DefaultView)));
    });

    [Fact]
    public void File_SaysWhatDoesNotFit() => MainThread.Run(() =>
    {
        Load("a.json", """[{"Address":{"Town":"Rome"},"Name":"Bruno"}]""", Row.Replace(">Name<", ">Address.Town<") + Header, out var missing);
        Assert.Equal(["City", "Amount"], missing.Order().Reverse());
        var wrong = Assert.Throws<InvalidDataException>(() => Load("a.csv", "City,Name,Amount\nRome,Bruno,many\n", Header + Row, out _));
        Assert.Equal("SharpReport.Preview.WrongValue", wrong.Message);
        Assert.Equal("SharpReport.Preview.NoRows", Assert.Throws<InvalidDataException>(() => Load("a.json", "{}", Row, out _)).Message);
    });

    /// <summary>A program may give a table. What it does not have is empty, as is the missing value of a database.</summary>
    [Fact]
    public void TableOfAProgram_IsPrinted() => MainThread.Run(() =>
    {
        var table = new DataTable { Columns = { { "Name", typeof(string) }, { "Row", typeof(int) } }, Rows = { { "Dora", 5 }, { "Carl", DBNull.Value } } };
        string row = Row + Row.Replace(">Name<", ">Row<").Replace("40, 56", "200, 56") + Row.Replace(">Name<", ">Other<").Replace("40, 56", "300, 56");
        Assert.Equal(["Carl", "Dora 5"], Lines(Pages("", "<SortColumn><ColumnName>Name</ColumnName></SortColumn>", row, table.DefaultView)).Select(line => line.TrimEnd()));
    });

    /// <summary>A report of SharpDevelop 4 that a program gives its rows.</summary>
    [Fact]
    public void OldReport_IsShownWithSampleRows() => MainThread.Run(() =>
    {
        var file = new System.Xml.XmlDocument();
        file.LoadXml(ReportFileTests.Sample().ToString());
        var model = (Items.ReportModel)new Xml.ModelLoader().Load(file.DocumentElement!);
        Assert.Equal(ICSharpCode.Reporting.Globals.PushPullModel.PushData, model.ReportSettings.DataModel);
        var creator = new ReportingFactory().ReportCreator(model, PreviewData.Sample(model).DefaultView);
        creator.BuildExportList();
        Assert.True(creator.Pages.Count > 1);
        var lines = string.Join('\n', Lines(creator.Pages));
        Assert.Contains("EntryType 1", lines);
        Assert.Contains("Message " + PreviewData.SampleRows, lines);
    });

    /// <summary>A program whose query finds nothing gives an empty list, or none. Headers and footers are printed all the same, also with sums and data items in them.</summary>
    [Theory]
    [InlineData("list", false)]
    [InlineData("list", true)]
    [InlineData("table", false)]
    [InlineData("table", true)]
    [InlineData("none", false)]
    [InlineData("none", true)]
    public void AReportWithoutRows_HasItsHeadersAndFooters(string rows, bool grouped) => MainThread.Run(() =>
    {
        var model = Model(grouped ? groups : "", "<SortColumn><ColumnName>Name</ColumnName></SortColumn>", grouped ? Header + Row : Row);
        string[] sections = ["ReportHeader", "ReportPageHeader", "ReportPageFooter", "ReportFooter"];
        foreach (var name in sections)
        {
            var items = model.SectionCollection.Single(section => section.Name == name).Items;
            items.Add(new Items.BaseTextItem { Name = "T", Text = name, Size = new(200, 20) });
            items.Add(new Items.BaseTextItem { Name = "S", Text = "=sum('Amount')", Location = new(210, 0), Size = new(200, 20) });
            items.Add(new Items.BaseTextItem { Name = "N", Location = new(420, 0), Size = new(20, 20) });
            items.Add(new Items.BaseDataItem { Name = "D", ColumnName = "Name", Location = new(450, 0), Size = new(100, 20) });
        }
        var factory = new ReportingFactory();
        var creator = rows switch
        {
            "list" => factory.ReportCreator(model, new List<object>()),
            "table" => factory.ReportCreator(model, new DataTable { Columns = { "City", "Name", { "Amount", typeof(decimal) } } }.DefaultView),
            _ => factory.ReportCreator(model),
        };
        creator.BuildExportList();
        var page = Assert.Single(creator.Pages);
        var lines = Lines([page]);
        // An empty text and an empty data item follow the sum.
        Assert.Equal(sections.Select(name => name + " 0").Order(), lines.Where(line => line.StartsWith("Report")).Select(line => line.TrimEnd()).Order());
        // Without a list the detail section is printed once, with nothing in its data items. An empty list has no rows.
        Assert.Equal(rows == "none", lines.Count > sections.Length);
        Assert.Single(new WpfReportViewer.PreviewViewModel(factory.ReportModel.ReportSettings, creator.Pages).Document.Pages);
        using var pdf = new MemoryStream();
        new Pdf.PdfExporter(creator.Pages).Run(pdf);
        Assert.True(pdf.Length > 0);
    });

    static DataTable Load(string name, string content, string detail, out IReadOnlyList<string> missing)
    {
        var folder = Directory.CreateTempSubdirectory("od-report-data-").FullName;
        try {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, content);
            return PreviewData.Load(Model(groups, "", detail), path, key => key, out missing);
        } finally {
            Directory.Delete(folder, true);
        }
    }
}
