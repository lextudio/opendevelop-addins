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
    public async Task RealContainer_StartStopAndDelete_FromPanel()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("OD_CONTAINER_INTEGRATION") == "1", "Set OD_CONTAINER_INTEGRATION=1 on macOS with the Apple container service and ubuntu:24.04 image available.");
        const string window = "ICSharpCode.ContainerManager.ContainersToolWindow";
        string name = "od-integration-" + Guid.NewGuid().ToString("N");
        async Task<(int ExitCode, string Output)> Cli(params string[] args)
        {
            using var process = new System.Diagnostics.Process { StartInfo = new System.Diagnostics.ProcessStartInfo("/usr/local/bin/container") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false } };
            foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (process.ExitCode, await stdout + await stderr);
        }
        async Task WaitForState(string state)
        {
            for (int i = 0; i < 150; i++) {
                var info = await Ide.InvokeAsync("od.extension-tool-window.read", window, "DetailsText");
                if (info.TryGetProperty("text", out var value) && (value.GetString() ?? "").Contains("State: " + state, StringComparison.Ordinal)) return;
                await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            Assert.Fail("Container did not reach " + state + ". " + Ide.Output);
        }
        try {
            var created = await Cli("run", "-d", "--name", name, "--entrypoint", "/bin/sleep", "ubuntu:24.04", "300");
            Assert.True(created.ExitCode == 0, created.Output);
            var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.ContainerManager.ShowContainersCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
            for (int i = 0; i < 100; i++) {
                var refresh = await Ide.InvokeAsync("od.extension-tool-window.click", window, "RefreshButton");
                if (refresh.TryGetProperty("executed", out var executed) && executed.GetBoolean()) break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            bool selected = false;
            for (int attempt = 0; attempt < 20 && !selected; attempt++) {
                var list = await Ide.InvokeAsync("od.extension-tool-window.select", window, "ContainerList", -1);
                if (list.TryGetProperty("count", out var count)) {
                    for (int index = 0; index < count.GetInt32(); index++) {
                        await Ide.InvokeAsync("od.extension-tool-window.select", window, "ContainerList", index);
                        for (int poll = 0; poll < 10; poll++) {
                            var details = await Ide.InvokeAsync("od.extension-tool-window.read", window, "DetailsText");
                            if (details.TryGetProperty("text", out var text) && (text.GetString() ?? "").Contains(name, StringComparison.Ordinal)) { selected = true; break; }
                            await Task.Delay(100, TestContext.Current.CancellationToken);
                        }
                        if (selected) break;
                    }
                }
                if (!selected) await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            Assert.True(selected, "Test container not found in the panel. " + Ide.Output);
            await WaitForState("Running");
            var stop = await Ide.InvokeAsync("od.extension-tool-window.click", window, "StopButton");
            Assert.True(stop.GetProperty("executed").GetBoolean(), stop.ToString());
            await WaitForState("Stopped");
            var start = await Ide.InvokeAsync("od.extension-tool-window.click", window, "StartButton");
            Assert.True(start.GetProperty("executed").GetBoolean(), start.ToString());
            await WaitForState("Running");
            stop = await Ide.InvokeAsync("od.extension-tool-window.click", window, "StopButton");
            Assert.True(stop.GetProperty("executed").GetBoolean(), stop.ToString());
            await WaitForState("Stopped");
            var delete = await Ide.InvokeAsync("od.extension-tool-window.click", window, "DeleteButton");
            Assert.True(delete.GetProperty("executed").GetBoolean(), delete.ToString());
            for (int i = 0; i < 100; i++) {
                var listed = await Cli("list", "--all", "--format", "json");
                Assert.True(listed.ExitCode == 0, listed.Output);
                if (!listed.Output.Contains(name, StringComparison.Ordinal)) return;
                await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            Assert.Fail("Test container was not deleted.");
        } finally {
            await Cli("stop", name);
            await Cli("delete", name);
        }
    }

    [Fact]
    public async Task NonWebProject_DoesNotOfferContainerSupport()
    {
        string directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-Plain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string project = Path.Combine(directory, "PlainProject.csproj");
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>", TestContext.Current.CancellationToken);
        try {
            var opened = await Ide.InvokeAsync("od.open-solution", project);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            await Ide.InvokeAsync("od.show-pad", "Projects");
            var menu = await Ide.InvokeAsync("od.project-browser.context-menu", "Project", "PlainProject");
            Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            Assert.DoesNotContain(menu.GetProperty("items").EnumerateArray(), item => item.TryGetProperty("id", out var id) && id.GetString() == "ICSharpCode.ContainerManager.AddContainerSupportCommand");
        } finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task ExistingDockerfile_IsNotOverwritten()
    {
        string directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-ExistingContainer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string project = Path.Combine(directory, "ExistingWeb.csproj");
        string dockerfile = Path.Combine(directory, "Dockerfile");
        const string original = "# user Dockerfile\nFROM example/image\n";
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(dockerfile, original, TestContext.Current.CancellationToken);
        try {
            var opened = await Ide.InvokeAsync("od.open-solution", project);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            await Ide.InvokeAsync("od.show-pad", "Projects");
            var started = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "ICSharpCode.ContainerManager.AddContainerSupportCommand", "ExistingWeb");
            Assert.True(started.GetProperty("started").GetBoolean(), started.ToString());
            JsonElement active = default;
            for (int i = 0; i < 100; i++) {
                active = await Ide.InvokeAsync("od.active-view");
                if (active.ToString().Contains("Dockerfile", StringComparison.Ordinal)) break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(active.ToString().Contains("Dockerfile", StringComparison.Ordinal), active + "\n" + Ide.Output);
            Assert.Equal(original, await File.ReadAllTextAsync(dockerfile, TestContext.Current.CancellationToken));
        } finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task ProjectMenu_CreatesDockerfile_AndFileMenuOpensContainers()
    {
        string directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-Container-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string project = Path.Combine(directory, "ContainerWeb.csproj");
        string dockerfile = Path.Combine(directory, "Dockerfile");
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(directory, "Program.cs"), "var app = WebApplication.Create(); app.Run();", TestContext.Current.CancellationToken);
        try {
            var opened = await Ide.InvokeAsync("od.open-solution", project);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var shown = await Ide.InvokeAsync("od.show-pad", "Projects");
            Assert.True(shown.GetProperty("found").GetBoolean(), shown.ToString());
            var started = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "ICSharpCode.ContainerManager.AddContainerSupportCommand", "ContainerWeb");
            Assert.True(started.GetProperty("started").GetBoolean(), started.ToString());
            for (int i = 0; i < 100 && !File.Exists(dockerfile); i++)
                await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.True(File.Exists(dockerfile), "Dockerfile was not created. " + Ide.Output);
            string contents = await File.ReadAllTextAsync(dockerfile, TestContext.Current.CancellationToken);
            Assert.Contains("mcr.microsoft.com/dotnet/aspnet:11.0", contents);
            Assert.Contains("ContainerWeb.csproj", contents);
            var layout = await Ide.InvokeAsync("od.project-browser.sticky-layout", null!, true);
            Assert.True(layout.GetProperty("success").GetBoolean(), layout.ToString());
            JsonElement fileMenu = default;
            for (int i = 0; i < 100; i++) {
                fileMenu = await Ide.InvokeAsync("od.project-browser.context-menu", "File", "Dockerfile");
                if (fileMenu.GetProperty("success").GetBoolean()) break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(fileMenu.GetProperty("success").GetBoolean(), fileMenu.ToString());
            started = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", "File", "ICSharpCode.ContainerManager.OpenContainersFromDockerfileCommand", "Dockerfile");
            Assert.True(started.GetProperty("started").GetBoolean(), started.ToString());
            JsonElement details = default;
            for (int i = 0; i < 100; i++) {
                details = await Ide.InvokeAsync("od.extension-tool-window.read", "ICSharpCode.ContainerManager.ContainersToolWindow", "DetailsText");
                if (details.GetProperty("success").GetBoolean() && details.GetProperty("text").GetString() == "Select a container to see its details.") break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(details.GetProperty("success").GetBoolean(), details.ToString());
            Assert.Equal("Select a container to see its details.", details.GetProperty("text").GetString());
        } finally {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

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
