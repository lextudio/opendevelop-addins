using System.Globalization;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.Views;
using ICSharpCode.Reporting.PageBuilder.ExportColumns;
using Xunit;
using static ICSharpCode.Reporting.Addin.Tests.ReportGroupingTests;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>The expression of an item comes before its text or its column, as in SharpDevelop 4.</summary>
public sealed class ReportExpressionTests
{
    public sealed record Line(string City, string Name, int Amount, decimal Price);

    static readonly Line[] rows = [new("Rome", "Bruno", 3, 1.5m), new("Berlin", "Dora", 2, 10m), new("Rome", "anna", 5, 2m)];

    static string Data(string expression, string more = "") => "<BaseDataItem><Location>40, 56</Location><Size>100, 20</Size><ColumnName>Name</ColumnName>"
        + $"<Expression>{expression}</Expression>{more}<Name>Name1</Name></BaseDataItem>";

    static string Text(string text, string expression) => "<BaseTextItem><Location>40, 56</Location><Size>100, 20</Size>"
        + $"<Text>{text}</Text><Expression>{expression}</Expression><Name>Text1</Name></BaseTextItem>";

    [Fact]
    public void DataItem_IsCalculatedForItsRow() => MainThread.Run(() =>
    {
        Assert.Equal([$"{4.5m}", $"{20.0m}", $"{10.0m}"], Lines(Pages("", "", Data("=Fields!Amount * Fields!Price"), rows)).Select(value => $"{decimal.Parse(value):0.0}"));
        Assert.Equal(["Dora, Berlin", "Bruno, Rome", "anna, Rome"], Lines(Pages(Group("City"), "", Data("=Fields!name + ', ' + Fields!City"), rows)));
        Assert.Equal(["Bruno", "Dora", "anna"], Lines(Pages("", "", Data(""), rows)));
        Assert.Equal(["6.00", "4.00", "10.00"], Lines(Pages("", "", Data("=Fields!Amount * 2", "<DataType>System.Decimal</DataType><FormatString>0.00</FormatString>"), rows))
            .Select(value => value.Replace(NumberFormatInfo.CurrentInfo.NumberDecimalSeparator, ".")));
    });

    [Theory]
    [InlineData("Fields!Price + 1", 2.5)]
    [InlineData("0.5 * Fields!Price", 0.75)]
    [InlineData("Fields!Price - Fields!Amount", -1.5)]
    [InlineData("0 - Fields!Price / 2", -0.75)]
    [InlineData("Fields!Price > 1 ? 1 : 0", 1)]
    [InlineData("Fields!Price * 0.1 * 3", 0.45)]
    [InlineData("Fields!Amount / 2.0", 1.5)]
    public void DecimalColumns_AreNumbers(string expression, double result) => MainThread.Run(()
        => Assert.Equal(result, double.Parse(Lines(Pages("", "", Data("=" + expression.Replace(">", "&gt;")), rows[..1])).Single())));

    [Fact]
    public void DecimalColumn_IsPartOfAText() => MainThread.Run(()
        => Assert.Equal($"{1.5m} EUR", Lines(Pages("", "", Data("=Fields!Price + ' EUR'"), rows[..1])).Single()));

    [Fact]
    public void ItemInARowItem_KnowsTheRow() => MainThread.Run(()
        => Assert.Equal(["Bruno!", "Dora!", "anna!"], Lines(Pages("", "", "<BaseRowItem><Location>30, 10</Location><Size>300, 40</Size><Items>"
            + Text("old", "=Fields!Name + '!'") + "</Items><Name>Row1</Name></BaseRowItem>", rows))));

    /// <summary>Also what is known only when the pages are complete, and sums, which in the header are those of the group.</summary>
    [Fact]
    public void TextItem_ShowsTheExpression() => MainThread.Run(() =>
    {
        Assert.Equal(["10", "7", "plain", "1 of 1", "(1)"], new[] { "=sum('Amount')", "=5 + 2", "plain", "=Globals!PageNumber + ' of ' + Globals!Pages", "='(' + Globals!TotalPages + ')'" }
            .Select(expression => Lines(Pages("", "", "", rows, Text("old", expression))).Single()));
        Assert.Equal(["Berlin 2", "Dora", "Rome 8", "Bruno", "anna"],
            Lines(Pages(Group("City"), "", Header.Replace("<Text>= sum('Amount')</Text>", "<Text>old</Text><Expression>= sum('Amount')</Expression>") + Row, rows)));
    });

    [Theory]
    [InlineData("=5 +", "")]
    [InlineData("=Unknown(3)", "")]
    [InlineData("=Fields!Name * 2", "<DataType>System.Decimal</DataType><FormatString>0.00</FormatString>")]
    [InlineData("=Fields!Name", "<DataType>System.Int32</DataType><FormatString>0</FormatString>")]
    [InlineData("=Fields!Nobody", "")]
    public void WrongExpression_ShowsItsError(string expression, string more) => MainThread.Run(() =>
    {
        var pages = Pages("", "", Data(expression, more), rows);
        var lines = Lines(pages);
        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.False(string.IsNullOrWhiteSpace(line) || line.StartsWith('=')));
        Assert.Equal(expression == "=Fields!Name", lines.Contains("Dora"));
        using var file = new System.IO.MemoryStream();
        new Pdf.PdfExporter(new System.Collections.ObjectModel.Collection<ExportPage>(pages)).Run(file);
        Assert.True(file.Length > 0);
    });

    /// <summary>The preview makes up the fields that only an expression names; those that it calculates with are numbers.</summary>
    [Fact]
    public void SampleRows_HaveTheFieldsOfTheExpressions() => MainThread.Run(() =>
    {
        const string expression = "=Fields!Amount * Fields!Price";
        var sample = PreviewData.Sample(Model("", "", Data(expression) + Text("", "=Fields!City")));
        Assert.Equal((typeof(decimal), typeof(decimal), typeof(string)),
            (sample.Columns["Amount"]!.DataType, sample.Columns["Price"]!.DataType, sample.Columns["City"]!.DataType));
        var lines = Lines(Pages("", "", Data(expression), sample.DefaultView));
        Assert.Equal(PreviewData.SampleRows, lines.Count);
        Assert.All(lines, line => Assert.True(decimal.TryParse(line, out _), line));
    });

    [Fact]
    public void DataItem_HasItsExpressionInProperties() => MainThread.Run(() =>
    {
        using var item = new DesignableItems.BaseDataItem();
        Assert.NotNull(System.ComponentModel.TypeDescriptor.GetProperties(item)["Expression"]);
    });
}
