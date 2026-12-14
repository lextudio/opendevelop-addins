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

    /// <summary>
    /// The editor's ghost text comes from the agent picked in the Chat window: pick it there, open a C# file and ask
    /// with Alt+\ (od.inline-completion.request). Runs the real agent CLI with the user's login, so it is opt-in:
    /// OD_CHAT_COMPLETION_AGENT=0 (OpenCode), 1 (Codex) or 2 (Claude Code), the index in the Chat window's agent list.
    /// The model is picked from the Chat window's model list: OD_CHAT_COMPLETION_MODEL, else a cheap one of that agent.
    /// </summary>
    [Fact]
    public async Task InlineCompletion_ComesFromTheAgentPickedInChat()
    {
        string? agent = Environment.GetEnvironmentVariable("OD_CHAT_COMPLETION_AGENT");
        Assert.SkipWhen(string.IsNullOrEmpty(agent), "Set OD_CHAT_COMPLETION_AGENT to run a signed-in agent CLI.");
        var cancel = TestContext.Current.CancellationToken;
        const string window = "OpenDevelop.Chat.ChatToolWindow";
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/View", "OpenDevelop.Chat.ShowChatCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The Chat command did not run: " + ran);
        JsonElement providers = default;
        for (int i = 0; i < 100; i++) {
            providers = await Ide.InvokeAsync("od.extension-tool-window.read", window, "ProviderList");
            if (providers.GetProperty("success").GetBoolean() && (providers.GetProperty("text").GetString() ?? "").Split('|').Length == 3)
                break;
            await Task.Delay(100, cancel);
        }
        var selected = await Ide.InvokeAsync("od.extension-tool-window.select", window, "ProviderList", int.Parse(agent));
        Assert.True(selected.GetProperty("success").GetBoolean(), "Could not pick the agent: " + selected);
        string model = Environment.GetEnvironmentVariable("OD_CHAT_COMPLETION_MODEL") is { Length: > 0 } chosen
            ? chosen
            : int.Parse(agent) switch { 0 => "opencode/deepseek-v4.1-flash-free", 1 => "gpt-6-luna", _ => "haiku" };
        // The model list is what the agent's CLI reports; pick the model from it as a user would.
        int index = -1;
        JsonElement models = default;
        for (int i = 0; i < 300 && index < 0; i++) {
            models = await Ide.InvokeAsync("od.extension-tool-window.read", window, "ModelList");
            index = Array.IndexOf((models.GetProperty("text").GetString() ?? "").Split('|'), model);
            if (index < 0)
                await Task.Delay(100, cancel);
        }
        Assert.True(index >= 0, $"{model} is not in the agent's model list: {models}");
        var picked = await Ide.InvokeAsync("od.extension-tool-window.select", window, "ModelList", index);
        Assert.True(picked.GetProperty("success").GetBoolean(), "Could not pick the model: " + picked);
        // The window saves the agent and its model as settings (Chat.Provider, Chat.Model.<agent>).
        await Task.Delay(1000, cancel);

        // Tools > Options > Text Editor > AI Completion follows the chat by default, and says with which model.
        const string page = "OpenDevelop.Chat.ChatCompletionOptionsPage";
        var follows = await Ide.InvokeAsync("od.options.extension-options-page", page, "UseChatModelBox", "");
        Assert.Equal("True", follows.GetProperty("value").GetString());
        var summary = await Ide.InvokeAsync("od.options.extension-options-page", page, "ChatModelText", "");
        Assert.Contains(model, summary.GetProperty("value").GetString() ?? "");

        string file = Path.Combine(Ide.ConfigDirectory, "Numbers.cs");
        const string text = "static class Numbers\n{\n\tstatic int Add(int a, int b)\n\t{\n\t\t\n\t}\n}\n";
        await File.WriteAllTextAsync(file, text, cancel);
        await OpenAsync(file);

        var sources = await Ide.InvokeAsync("od.inline-completion.sources");
        Assert.Contains(sources.GetProperty("sources").EnumerateArray(), source => source.GetProperty("displayName").GetString() == "Chat agent");

        int caret = text.IndexOf("\t\t\n\t}", StringComparison.Ordinal) + 2;
        var answer = await Ide.InvokeAsync("od.inline-completion.request", caret, 90);
        Assert.True(answer.GetProperty("success").GetBoolean(), "No suggestion from the agent: " + answer);
        Assert.Contains("a + b", answer.GetProperty("suggestion").GetString() ?? "");
    }
}
