using System.Xml.Linq;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Class Diagram add-in in the installed IDE: its command on a project's context menu, the Roslyn model of a project's
/// sources, and the rendered .cd editor with MSAGL's orthogonal routes. Moved from the OpenDevelop repository's integration
/// suite (AddInTests.ProjectContextMenu_ContainsClassDiagram) with the add-in.
/// </summary>
public sealed class ClassDiagramTests() : AddInTestBase("ClassDiagramAddin", "ClassDiagramAddin.addin")
{
    static string FixturePath(params string[] parts)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string candidate = Path.Combine([d.FullName, "tests", "fixtures", .. parts]);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Could not locate tests/fixtures/" + string.Join('/', parts));
    }

    static string SolutionPath => FixturePath("CoverageFixture", "CoverageFixture.sln");

    [Fact]
    public async Task ProjectContextMenu_OffersClassDiagram_AndTheDiagramRenders()
    {
        var opened = await Ide.InvokeAsync("od.open-solution", SolutionPath);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

        var shown = await Ide.InvokeAsync("od.show-pad", "Projects");
        Assert.True(shown.GetProperty("found").GetBoolean(), shown.ToString());

        var menu = await Ide.InvokeAsync("od.project-context-menu", "CoverageLib");
        Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
        var labels = menu.GetProperty("labels").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("Class Diagram", labels);

        var model = await Ide.InvokeAsync("od.class-diagram-project-model", "CoverageLib");
        Assert.True(model.GetProperty("success").GetBoolean(), model.ToString());
        var sources = model.GetProperty("sourceFiles").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Contains(sources, path => path.Replace('\\', '/').EndsWith("CoverageLib/Calculator.cs"));
        Assert.True(model.GetProperty("typeCount").GetInt32() > 0, model.ToString());

        var temporaryDirectory = Path.Combine(Path.GetTempPath(), "OpenDevelop-ClassDiagram-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryDirectory);
        var diagramPath = Path.Combine(temporaryDirectory, "CoverageLib.cd");
        var inheritanceSource = Path.Combine(temporaryDirectory, "DiagramTypes.cs");
        File.WriteAllText(inheritanceSource, "namespace DiagramFixture; class BaseType { } class DerivedType : BaseType { }");
        new XDocument(new XElement("ClassDiagram",
            new XAttribute("Version", "2"),
            sources.Append(inheritanceSource).Select(path => new XElement("Source", new XAttribute("File", path)))))
            .Save(diagramPath);
        try
        {
            var openedDiagram = await Ide.InvokeAsync("od.open-file", diagramPath);
            Assert.True(openedDiagram.GetProperty("opened").GetBoolean(), openedDiagram.ToString());
            Assert.Equal("ICSharpCode.SharpDevelop.Extensibility.ExtensionEditorView", openedDiagram.GetProperty("viewContentType").GetString());

            // The extension's content renders asynchronously.
            var canvas = await Ide.InvokeAsync("od.class-diagram-canvas", diagramPath);
            for (int i = 0; i < 100 && !(canvas.GetProperty("success").GetBoolean() && canvas.GetProperty("cardCount").GetInt32() > 0 && canvas.GetProperty("routeCount").GetInt32() > 0); i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                canvas = await Ide.InvokeAsync("od.class-diagram-canvas", diagramPath);
            }
            Assert.True(canvas.GetProperty("success").GetBoolean(), canvas.ToString());
            Assert.True(canvas.GetProperty("cardCount").GetInt32() > 0, canvas.ToString());
            Assert.True(canvas.GetProperty("fitToCanvasAvailable").GetBoolean(), canvas.ToString());
            Assert.False(canvas.GetProperty("dependenciesChecked").GetBoolean(), canvas.ToString());
            Assert.True(canvas.GetProperty("routeCount").GetInt32() > 0, canvas.ToString());
            Assert.True(canvas.GetProperty("allRoutesOrthogonal").GetBoolean(), canvas.ToString());
            Assert.True(canvas.GetProperty("allRouteEndpointsOnCardBoundaries").GetBoolean(), canvas.ToString());
            Assert.Contains(" types,", canvas.GetProperty("status").GetString());
        }
        finally
        {
            await Ide.InvokeAsync("od.close-active-view");
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }
}
