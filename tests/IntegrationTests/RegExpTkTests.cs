using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Regular Expressions Toolkit in the installed IDE: an out-of-process OpenDevelop.Extensibility extension whose
/// Remote UI tool window runs in the add-in host. Moved from the OpenDevelop repository's integration suite with the
/// add-in.
/// </summary>
public sealed class RegExpTkTests() : AddInTestBase("RegExpTk", "RegExpTk.addin")
{
    [Fact]
    public async Task RegExpTk_FindsMatchesThroughTheNewApi()
    {
        // Tools > Regular Expressions Toolkit shows the window; text typed into it reaches the add-in host, and Find
        // reports the matches back.
        const string window = "ICSharpCode.RegExpTk.RegExpTkToolWindow";
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.RegExpTk.RegExpTkCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The RegExpTk command did not run: " + ran);
        async Task RetryAsync(string what, Func<Task<JsonElement>> action, Func<JsonElement, bool> done)
        {
            JsonElement result = default;
            for (int i = 0; i < 100; i++) {
                result = await action();
                if (result.GetProperty("success").GetBoolean() && done(result))
                    return;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Fail(what + ": " + result);
        }
        await RetryAsync("Ready", () => Ide.InvokeAsync("od.extension-tool-window.read", window, "StatusText"), r => r.GetProperty("text").GetString() == "Ready");
        await RetryAsync("Pattern", () => Ide.InvokeAsync("od.extension-tool-window.set-text", window, "PatternBox", "a(b)"), _ => true);
        await RetryAsync("Input", () => Ide.InvokeAsync("od.extension-tool-window.set-text", window, "InputBox", "ab xab"), _ => true);
        await RetryAsync("Find", () => Ide.InvokeAsync("od.extension-tool-window.click", window, "FindButton"), r => r.GetProperty("executed").GetBoolean());
        await RetryAsync("Status", () => Ide.InvokeAsync("od.extension-tool-window.read", window, "StatusText"), r => r.GetProperty("text").GetString() == "2 matches");
    }
}
