using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Code Quality add-in in the installed IDE: an in-process OpenDevelop.Extensibility extension. Moved from the
/// OpenDevelop repository's integration suite with the add-in.
/// </summary>
public sealed class CodeQualityTests() : AddInTestBase("CodeQuality", "CodeQuality.addin")
{
    const string ViewType = "ICSharpCode.CodeQuality.Gui.AnalyzeCodeQualityViewContent";

    [Fact]
    public async Task CodeQuality_OpensFromTheAnalysisMenu()
    {
        // Analysis > Analyze Code Quality opens the add-in's view.
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Analysis", "ICSharpCode.CodeQuality.Gui.AnalyzeCodeQualityCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The Code Quality command did not run: " + ran);
        try {
            string typeName = "";
            for (int i = 0; i < 100 && typeName != ViewType; i++) {
                var view = await Ide.InvokeAsync("od.active-view");
                typeName = view.TryGetProperty("typeName", out var name) ? name.GetString() ?? "" : "";
                if (typeName != ViewType)
                    await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Equal(ViewType, typeName);
        } finally {
            await Ide.InvokeAsync("od.close-active-view");
        }
    }
}
