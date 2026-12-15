using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Container Manager add-in in the installed IDE: an out-of-process OpenDevelop.Extensibility extension whose Remote UI
/// window runs in the add-in host. Moved from the OpenDevelop repository's integration suite with the add-in.
/// </summary>
public sealed class ContainerManagerTests() : AddInTestBase("ContainerManager", "ContainerManager.addin")
{
    [Fact]
    public async Task ContainerManager_Opens_AsAnExtensionToolWindow()
    {
        // Tools > Container Manager shows the extension's Remote UI window; its footer or info bar reports the
        // container tool's state from the add-in host, whether or not the tool is installed on this machine.
        const string window = "ICSharpCode.ContainerManager.ContainersToolWindow";
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.ContainerManager.ShowContainersCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The Container Manager command did not run: " + ran);
        JsonElement details = default;
        for (int i = 0; i < 100; i++) {
            details = await Ide.InvokeAsync("od.extension-tool-window.read", window, "DetailsText");
            // The window exists before the add-in host's data reaches it, and then the text is still empty.
            if (details.GetProperty("success").GetBoolean() && details.GetProperty("text").GetString() != "")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(details.GetProperty("success").GetBoolean(), "The Containers window did not show: " + details);
        Assert.Equal("Select a container to see its details.", details.GetProperty("text").GetString());
        string state = "";
        for (int i = 0; i < 100 && state.Length == 0; i++) {
            var footer = await Ide.InvokeAsync("od.extension-tool-window.read", window, "FooterText");
            var info = await Ide.InvokeAsync("od.extension-tool-window.read", window, "InfoText");
            state = (footer.GetProperty("text").GetString() ?? "") + (info.GetProperty("text").GetString() ?? "");
            if (state.Length == 0)
                await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.NotEqual("", state);
        // The preset button is in the tool bar (read, never click: with a running container service it opens a dialog).
        var preset = await Ide.InvokeAsync("od.extension-tool-window.read", window, "PresetButton");
        Assert.True(preset.GetProperty("success").GetBoolean(), "The New Container from Preset button is missing: " + preset);
    }
}
