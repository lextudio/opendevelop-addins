using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Chat add-in in the installed IDE: an out-of-process OpenDevelop.Extensibility extension whose Remote UI tool window
/// runs in the add-in host. Moved from the OpenDevelop repository's integration suite with the add-in.
/// </summary>
public sealed class ChatTests() : AddInTestBase("OpenDevelop.Chat", "OpenDevelop.Chat.addin")
{
    [Fact]
    public async Task Chat_Opens_AsAnExtensionToolWindow()
    {
        // View > Chat shows the Remote UI tool window, whose view model runs in the add-in host and lists the providers
        // there.
        const string window = "OpenDevelop.Chat.ChatToolWindow";
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/View", "OpenDevelop.Chat.ShowChatCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The Chat command did not run: " + ran);
        JsonElement providers = default;
        for (int i = 0; i < 100; i++) {
            providers = await Ide.InvokeAsync("od.extension-tool-window.read", window, "ProviderList");
            if (providers.GetProperty("success").GetBoolean() && (providers.GetProperty("text").GetString() ?? "").Split('|').Length == 3)
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(providers.GetProperty("success").GetBoolean(), "The Chat tool window did not show: " + providers);
        // OpenCode, Codex and Claude Code.
        Assert.Equal(3, (providers.GetProperty("text").GetString() ?? "").Split('|').Length);
        // The session history stays hidden until the tool bar toggles it, as in VS Code.
        var history = await Ide.InvokeAsync("od.extension-tool-window.read", window, "SessionList");
        Assert.True(history.GetProperty("success").GetBoolean(), "No session list: " + history);
        var status = await Ide.InvokeAsync("od.extension-tool-window.read", window, "StatusText");
        Assert.False(string.IsNullOrEmpty(status.GetProperty("text").GetString()), "No status line: " + status);
    }
}
