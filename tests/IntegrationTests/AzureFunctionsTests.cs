using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Azure Functions add-in in the installed IDE: an out-of-process OpenDevelop.Extensibility extension. Core Tools is a shell
/// script standing in for func (Linux and macOS); the IDE and the add-in host run for real, only the CLI is canned.
/// </summary>
public sealed class AzureFunctionsTests() : AddInTestBase("AzureFunctions", "AzureFunctions.addin")
{
    const string Window = "ICSharpCode.AzureFunctions.AzureFunctionsToolWindow";
    readonly string fakeDirectory = Path.Combine(Path.GetTempPath(), "od-fake-func-" + Guid.NewGuid().ToString("N"));

    protected override Task<AddInIde> StartIdeAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The canned func is a shell script.");
        Directory.CreateDirectory(fakeDirectory);
        var func = Path.Combine(fakeDirectory, "func");
        File.WriteAllText(func, "#!/bin/sh\necho 4.0.7030\n");
        File.SetUnixFileMode(func, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> { ["OD_FUNC"] = func, ["OD_AZURITE"] = Path.Combine(fakeDirectory, "missing") });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(fakeDirectory, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task AzureFunctions_ShowsTheToolsFound_FromACannedFunc()
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.AzureFunctions.ShowAzureFunctionsCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        JsonElement read = default;
        for (int i = 0; i < 100; i++) {
            read = await Ide.InvokeAsync("od.extension-tool-window.read", Window, "StatusText");
            if (read.GetProperty("success").GetBoolean() && read.GetProperty("text").GetString() is { } t && t.Contains("func: 4.0.7030"))
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        var text = read.GetProperty("text").GetString();
        Assert.Contains("func: 4.0.7030", text);
        // OD_AZURITE names a file that does not exist, so the override wins and Azurite is reported missing.
        Assert.Contains("Azurite: not found", text);
    }
}
