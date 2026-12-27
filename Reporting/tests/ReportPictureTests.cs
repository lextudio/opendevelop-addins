using System.ComponentModel.Design;
using System.IO;
using System.Xml;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.DesignerBinding;
using ICSharpCode.Reporting.Addin.XML;
using Xunit;

namespace ICSharpCode.Reporting.Addin.Tests;

public class ReportPictureTests
{
    // From the sample reports of SharpDevelop 4, whose pictures come from a file or from a column of the data.
    const string Section = """
        <BaseSection>
            <Name>ReportFooter</Name>
            <Size>727, 91</Size>
            <Items>
                <BaseImageItem>
                    <ImageSource>File</ImageSource>
                    <Location>83, 13</Location>
                    <Name>Picture1</Name>
                    <Size>568, 36</Size>
                    <ScaleImageToSize>False</ScaleImageToSize>
                    <RelativeFileName>..\Logos\Banner.gif</RelativeFileName>
                    <ImageFileName>D:\Samples\Logos\Banner.gif</ImageFileName>
                </BaseImageItem>
                <BaseImageItem>
                    <ImageSource>Database</ImageSource>
                    <Location>20, 57</Location>
                    <Name>Picture2</Name>
                    <Size>30, 30</Size>
                    <ColumnName>Image</ColumnName>
                    <BaseTableName>Events</BaseTableName>
                    <DataType>System.Byte[]</DataType>
                </BaseImageItem>
            </Items>
        </BaseSection>
        """;

    /// <summary>A report that is opened and saved keeps the sources of its pictures, also when a picture was deleted and brought back.</summary>
    [Fact]
    public void SourceOfAPicture_IsKeptWhenTheReportIsSaved() => ReportDesignerUndoTests.OnSurface((surface, undo) =>
    {
        var document = new XmlDocument();
        document.LoadXml(Section);
        var section = (BaseSection)new ReportDefinitionDeserializer().Load(document.DocumentElement, null);
        ((IDesignerHost)surface.GetService(typeof(IDesignerHost))!).Container.Add(section);
        string[] expected = ["File", @"D:\Samples\Logos\Banner.gif", @"..\Logos\Banner.gif", "Database", "Image", "Events", "System.Byte[]"];
        Assert.Equal(expected, Sources(section));

        ReportDesignerUndoTests.Run(surface, StandardCommands.Delete, "Picture1", "Picture2");
        Assert.Empty(Sources(section));
        undo.Undo();
        Assert.Equal(expected.Order(), Sources(section).Order());
    });

    static string[] Sources(BaseSection section)
    {
        var text = new StringWriter();
        using (var xml = new XmlTextWriter(text))
            new ReportDesignerWriter().Save(section, xml);
        var saved = new XmlDocument();
        saved.LoadXml(text.ToString());
        return new[] { "Picture1", "Picture2" }.Select(name => saved.SelectSingleNode($"//BaseImageItem[Name='{name}']")).OfType<XmlNode>()
            .SelectMany(picture => new[] { "ImageSource", "ImageFileName", "RelativeFileName", "ColumnName", "BaseTableName", "DataType" }
                .Select(property => picture[property]?.InnerText)).OfType<string>().ToArray();
    }
}
