using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Data add-in (Database Explorer) in the installed IDE: an in-process OpenDevelop.Extensibility extension. Moved from
/// the OpenDevelop repository's integration suite with the add-in.
/// </summary>
public sealed class DataTests() : AddInTestBase("ICSharpCode.Data.Addin", "ICSharpCode.Data.Addin.addin")
{
    [Fact]
    public async Task DatabaseExplorer_ShowsAsAnExtensionToolWindow()
    {
        // The Database Explorer is an extension tool window whose content is the add-in's own WPF control (connection
        // tool bar and database tree).
        const string window = "ICSharpCode.Data.Addin.DatabaseExplorerToolWindow";
        var shown = await Ide.InvokeAsync("od.show-pad", "DatabaseExplorerToolWindow");
        Assert.True(shown.GetProperty("found").GetBoolean(), shown.ToString());
        JsonElement panel = default;
        for (int i = 0; i < 100; i++) {
            panel = await Ide.InvokeAsync("od.extension-tool-window.read", window, "dockPanel");
            if (panel.GetProperty("success").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(panel.GetProperty("success").GetBoolean(), "The Database Explorer did not render: " + panel);
    }
}
