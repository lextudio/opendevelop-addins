using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.Reporting.Factories;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reporting.WpfReportViewer;
using ICSharpCode.Reporting.Xml;
using Xunit;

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
        var factory = new ReportingFactory();
        var creator = factory.ReportCreator((ReportModel)new ModelLoader().Load(report.DocumentElement!));
        creator.BuildExportList();
        var page = new PreviewViewModel(factory.ReportModel.ReportSettings, creator.Pages).Document.Pages[0].GetPageRoot(false);
        var sections = page.Children.OfType<Canvas>().ToList();
        Assert.NotEmpty(sections);
        Assert.All(sections, section => Assert.Equal(shown, ((SolidColorBrush)section.Background).Color.ToString()));
    });
}
