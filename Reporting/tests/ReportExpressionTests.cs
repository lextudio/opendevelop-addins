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

    /// <summary>An expression in the text of an item is calculated for the row too, as one in Expression is, and in a group's header for its first row.</summary>
    [Fact]
    public void Text_IsCalculatedForItsRow() => MainThread.Run(() =>
    {
        Assert.Equal(["Bruno", "Dora", "anna"], Lines(Pages("", "", Text("=Fields!Name", ""), rows)));
        Assert.Equal(["1.5", "1", "2.5"], Lines(Pages("", "", Text("=Fields!Amount / 2", ""), rows)).Select(value => value.Replace(NumberFormatInfo.CurrentInfo.NumberDecimalSeparator, ".")));
        Assert.Equal(["1 of 1: Bruno 10"], Lines(Pages("", "", Text("=Globals!PageNumber + ' of ' + Globals!Pages + ': ' + Name + ' ' + sum('Amount')", ""), rows)).Take(1));
        Assert.Equal(["Berlin in Berlin", "Dora", "Rome in Rome", "Bruno", "anna"],
            Lines(Pages(Group("City"), "", Header.Replace("= sum('Amount')", "='in ' + Fields!City") + Text("=Fields!Name", ""), rows)));
        var sample = PreviewData.Sample(Model("", "", Text("=Fields!Price * 2", "")));
        Assert.Equal(typeof(decimal), sample.Columns["Price"]!.DataType);
    });

    /// <summary>The "=" at the start may be missing. A plain text stays one.</summary>
    [Theory]
    [InlineData("Fields!Amount * 2", "6")]
    [InlineData("sum('Amount')", "10")]
    [InlineData("if (Amount = 3) then 'three' else 'other'", "three")]
    [InlineData("Fields!Amount == 3", "True")]
    [InlineData("Globals!PageNumber + ' of ' + Globals!Pages", "1 of 1")]
    [InlineData("Total: =sum('Amount')", "10")]
    [InlineData("  = 5 + 2", "7")]
    [InlineData("Total", "Total")]
    [InlineData("Plain text, no. 5", "Plain text, no. 5")]
    public void ExpressionWithoutEqualsSign_IsCalculated(string expression, string expected) => MainThread.Run(()
        => Assert.Equal(expected, Lines(Pages("", "", Text("old", expression), rows)).First()));

    static Items.ReportModel Parameterized()
    {
        var model = Model("", "", "");
        model.ReportSettings.ParameterCollection.Add(new BasicParameter("p1", "PV"));
        model.ReportSettings.ParameterCollection.Add(new BasicParameter("City", "Paris"));
        model.ReportSettings.ParameterCollection.Add(new BasicParameter("factor", "3"));
        return model;
    }

    static string[] Results(IEnumerable<string> expressions, System.Collections.IEnumerable list) => expressions.Select(expression =>
    {
        var model = Parameterized();
        model.DetailSection.Items.Add(new Items.BaseTextItem { Name = "Text1", Expression = "=" + expression, Location = new(40, 56), Size = new(400, 20) });
        var builder = new PageBuilder.DataPageBuilder(model, list);
        builder.BuildExportList();
        return Lines(builder.Pages).First();
    }).ToArray();

    /// <summary>The names and functions of SharpDevelop 4: its own tests of them, and its sample reports. A parameter comes before a column.</summary>
    [Theory]
    [InlineData("'Report with Parameter : ' + p1", "Report with Parameter : PV")]
    [InlineData("'This Report contains : ' + count() + ' DataRows'", "This Report contains : 3 DataRows")]
    [InlineData("Name + ', ' + City + ', ' + Fields!City", "Bruno, Paris, Rome")]
    [InlineData("factor * 2", "6")]
    [InlineData("count(Amount)", "3")]
    [InlineData("count(Amount, current > 2)", "2")]
    [InlineData("count('City', current == 'rome')", "2")]
    [InlineData("sum(Amount) + '/' + sum('Amount')", "10/10")]
    [InlineData("sum(Amount, current * 2)", "20")]
    [InlineData("'Average ' + avg(Price)", "Average 4.5")]
    [InlineData("average('Price')", "4.5")]
    [InlineData("max(Price) + min(Amount)", "12")]
    [InlineData("maximum(Amount) - minimum(Amount)", "3")]
    [InlineData("max(3, 5) + Max(Fields!Amount, 1)", "8")]
    [InlineData("iif(true, 'yes', 'no') + iif(false, 1, 2)", "yes2")]
    [InlineData("null == nothing", "True")]
    [InlineData("p1 == 'pv' && Name != 'Dora' && 'b' > 'A'", "True")]
    [InlineData("Substring('SharpDevelop',0,5) + '-' + Substring('SharpDevelop',5)", "Sharp-Develop")]
    [InlineData("ToString('{0}: {1:000}', p1, Amount)", "PV: 003")]
    [InlineData("dateAdd(today(),d,1) == dateAdd(today(),'D',1) && dateAdd(today(),w,1) > today()", "True")]
    [InlineData("dateSubtract(dateAdd(today(),d,1),today())", "1.00:00:00")]
    [InlineData("PageNumber() + ' of ' + TotalPages() + ' ' + ReportName()", "1 of 1 Report1")]
    [InlineData("Nobody", "Unknown symbol 'Nobody'.")]
    [InlineData("sum(Nobody)", "<Nobody> not found")]
    [InlineData("today(1)", "Wrong number of Arguments in today")]
    public void NamesAndFunctionsOfSharpDevelop4(string expression, string result) => MainThread.Run(() =>
    {
        var separator = NumberFormatInfo.CurrentInfo.NumberDecimalSeparator;
        Assert.Equal(result, Results([expression], rows).Single().Replace(separator, "."));
    });

    /// <summary>The conditions and operators of SharpDevelop 4: its own tests of them. A name with "=" at the start is assigned to, as before.</summary>
    [Theory]
    [InlineData("if (true) then 1", "1")]
    [InlineData("if (false) then 1", "")]
    [InlineData("if (false) then 1 else 2 + 3", "5")]
    [InlineData("IF (Amount > 100) THEN 'many' OTHERWISE 'few'", "few")]
    [InlineData("if (Amount is 2) then 'two' else if (Amount = 3) then 'three' else 'more'", "three")]
    [InlineData("iif(Name = 'bruno', 'yes', 'no')", "yes")]
    [InlineData("1 = 1 and 1 <> 2", "True")]
    [InlineData("1 is 2 or false", "False")]
    [InlineData("Parameters!p1 = 'PV'", "True")]
    [InlineData("Fields!Amount % 2", "1")]
    [InlineData("2 * 3 ^ 2", "18")]
    [InlineData("'it''s ' + '' + \"it's\"", "it's it's")]
    [InlineData("-(Fields!Amount) + 1", "-2")]
    [InlineData("x = 5", "5")]
    [InlineData("1 + 2 * 3 == 7 ? 'a' : 'b'", "a")]
    public void ConditionsAndOperatorsOfSharpDevelop4(string expression, string result) => MainThread.Run(()
        => Assert.Equal(result, Results([expression], rows).Single()));

    /// <summary>A division keeps its decimals, as in SharpDevelop 4, also when both numbers are whole. Amount is a whole number, Price a decimal.</summary>
    [Theory]
    [InlineData("5 / 2", "2.5")]
    [InlineData("6 / 2", "3")]
    [InlineData("7 / 2 * 2", "7")]
    [InlineData("5.0 / 2", "2.5")]
    [InlineData("1.5 / 0.5", "3")]
    [InlineData("Fields!Amount / 2", "1.5")]
    [InlineData("Fields!Price / 4", "0.375")]
    [InlineData("count() / 2", "1.5")]
    [InlineData("10000000000000000000000 / 4", "2.5E+21")]
    public void Division_KeepsItsDecimals(string expression, string result) => MainThread.Run(()
        => Assert.Equal(result, Results([expression], rows).Single().Replace(NumberFormatInfo.CurrentInfo.NumberDecimalSeparator, ".")));

    /// <summary>A name that is also a word of the language is still a name after Fields!.</summary>
    [Fact]
    public void WordsOfTheLanguage_CanBeColumns() => MainThread.Run(() =>
    {
        var table = new System.Data.DataTable { Columns = { "If", "Is", "And" }, Rows = { { "a", "b", "c" } } };
        Assert.Equal(["abc"], Results(["Fields!If + Fields!Is + Fields!And"], table.DefaultView));
    });

    [Fact]
    public void UserAndTime_AreThoseOfTheReport() => MainThread.Run(() =>
    {
        Assert.Equal([Environment.UserName, CultureInfo.CurrentCulture.ThreeLetterISOLanguageName], Results(["User!UserId", "User!Language"], rows));
        var before = DateTime.Now;
        var pages = Pages("", "", Data("=Globals!ExecutionTime"), Enumerable.Repeat(rows[0], 200));
        Assert.True(pages.Count > 1);
        var time = Assert.Single(pages.Select(page => page.PageInfo.ExecutionTime).Distinct());
        Assert.InRange(time, before, DateTime.Now);
        Assert.Equal($"{time}", Assert.Single(Lines(pages).Distinct()));
    });

    /// <summary>A header of a page counts all rows, also when the page begins within a group.</summary>
    [Theory]
    [InlineData("='All ' + count() + ' ' + sum('Amount')", "All 150 150")]
    [InlineData("='All ' + count()", "All 150")]
    [InlineData("='All ' + sum('Amount')", "All 150")]
    [InlineData("='All ' + max('Amount') + avg('Amount')", "All 11")]
    public void PageHeader_IsForAllRows(string text, string expected) => MainThread.Run(() =>
    {
        var model = Model(Group("City"), "", Header + Row);
        model.PageHeader.Items.Add(new Items.BaseTextItem { Name = "Text1", Text = text, Location = new(300, 5), Size = new(200, 20) });
        var many = Enumerable.Range(0, 150).Select(index => new Line($"City {index / 5:00}", "Name", 1, 1)).ToList();
        var builder = new PageBuilder.DataPageBuilder(model, many);
        builder.BuildExportList();
        var headers = Lines(builder.Pages).Where(line => line.StartsWith("All", StringComparison.Ordinal)).ToList();
        Assert.True(headers.Count > 3);
        Assert.Equal(expected, Assert.Single(headers.Distinct()));
    });

    /// <summary>The preview makes up the columns of the functions too.</summary>
    [Fact]
    public void SampleRows_HaveTheColumnsOfTheFunctions() => MainThread.Run(() =>
    {
        var sample = PreviewData.Sample(Model("", "", Text("", "=count(City) + avg(Amount) + max('Price') + max(3, 5)")));
        Assert.Equal(["Amount Decimal", "City String", "Price Decimal"], sample.Columns.Cast<System.Data.DataColumn>().Select(column => $"{column.ColumnName} {column.DataType.Name}").Order());
        Assert.Equal(["30"], Results(["count(City)"], sample.DefaultView));
    });

    [Fact]
    public void ReportWithoutRows_CountsNone() => MainThread.Run(() =>
    {
        var model = Model("", "", "");
        model.PageHeader.Items.Add(new Items.BaseTextItem { Name = "Text1", Text = "=count() + ' ' + avg(Amount)", Location = new(300, 5), Size = new(200, 20) });
        var builder = new PageBuilder.DataPageBuilder(model, Array.Empty<Line>());
        builder.BuildExportList();
        Assert.Equal(["0 0"], Lines(builder.Pages));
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
