using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Google Cloud add-in in the installed IDE: an out-of-process OpenDevelop.Extensibility extension. Neither journey needs a
/// Google account or gcloud; the logic is covered by the unit tests behind a fake command runner.
/// </summary>
public sealed class GoogleCloudTests() : AddInTestBase("GoogleCloud", "GoogleCloud.addin")
{
    [Fact]
    public async Task GoogleCloud_Opens_AsAnExtensionToolWindow()
    {
        // Tools > Google Cloud shows the Remote UI window; its status line reports gcloud's state from the add-in host,
        // whether or not gcloud is installed on this machine.
        const string window = "ICSharpCode.GoogleCloud.GoogleCloudToolWindow";
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.GoogleCloud.ShowGoogleCloudCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The Google Cloud command did not run: " + ran);
        JsonElement status = default;
        for (int i = 0; i < 100; i++) {
            status = await Ide.InvokeAsync("od.extension-tool-window.read", window, "StatusText");
            // The window exists before the add-in host's data reaches it, and then the text is still empty.
            if (status.GetProperty("success").GetBoolean() && status.GetProperty("text").GetString() != "")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(status.GetProperty("success").GetBoolean(), "The Google Cloud window did not show: " + status);
        Assert.StartsWith("gcloud", status.GetProperty("text").GetString());
        var details = await Ide.InvokeAsync("od.extension-tool-window.read", window, "DetailsText");
        Assert.Equal("Select a service to see its details.", details.GetProperty("text").GetString());
    }
}
