using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// C# edits applied to a program that runs in a real Linux container: started there by F5 with a Docker launch profile, or already
/// running when the debugger is attached. The program prints a text again and again, and the edit changes that text.
/// </summary>
public sealed class ContainerHotReloadTests() : AddInTestBase("ContainerManager", "ContainerManager.addin")
{
    const string Image = "mcr.microsoft.com/dotnet/runtime:10.0";
    const string Containers = "ICSharpCode.ContainerManager.ContainersToolWindow";
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly string directory = Path.Combine(Path.GetTempPath(), "od-container-hr-" + Guid.NewGuid().ToString("N"));
    readonly string container = "od-hot-reload-" + Guid.NewGuid().ToString("N")[..8];
    string Project => Path.Combine(directory, "ContainerLoop.csproj");
    string Source => Path.Combine(directory, "Program.cs");
    string Output => Path.Combine(directory, "bin", "Debug", "net10.0");
    // What the containers mount: the build they started with
    string Deployed => Path.Combine(directory, "deployed");

    public override async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("OD_CONTAINER_INTEGRATION") == "1",
            "Set OD_CONTAINER_INTEGRATION=1 on macOS with the Apple container service and the image " + Image + ".");
        Directory.CreateDirectory(Path.Combine(directory, "Properties"));
        await File.WriteAllTextAsync(Project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
            </Project>
            """, Token);
        await File.WriteAllTextAsync(Source, """
            while (true) {
                Console.WriteLine(Greeter.Text());
                Thread.Sleep(300);
            }

            static class Greeter
            {
                public static string Text() => "text-before";
            }
            """, Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "Properties", "launchSettings.json"), """
            { "profiles": { "Container": { "commandName": "Docker" } } }
            """, Token);
        await base.InitializeAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null)
            await base.DisposeAsync();
        if (!Directory.Exists(directory))
            return;
        await CliAsync("stop", "-t", "1", container);
        await CliAsync("delete", container);
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    static async Task<(int ExitCode, string Output)> CliAsync(params string[] arguments)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo("/usr/local/bin/container") { RedirectStandardOutput = true, RedirectStandardError = true } };
        foreach (string argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    async Task<bool> LogsContainAsync(string text) => (await CliAsync("logs", container)).Output.Contains(text);

    async Task<string> DebugOutputAsync() => (await Ide.InvokeAsync("od.debug.output")).ToString();

    async Task WaitAsync(string what, int seconds, Func<Task<bool>> condition)
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < seconds; await Task.Delay(300, Token))
            if (await condition())
                return;
        Assert.Fail($"{what} did not happen in {seconds} s. Session: {await Ide.InvokeAsync("od.hot-reload.session")}\nDebug output: {await DebugOutputAsync()}\n{Ide.Output}");
    }

    async Task<bool> SessionIsReadyAsync()
    {
        var session = await Ide.InvokeAsync("od.hot-reload.session");
        return session.GetProperty("active").GetBoolean() && session.GetProperty("state").GetString() == "Ready";
    }

    /// <summary>Types a new text over the old one, without saving, and applies it; again while the project's references are being loaded.</summary>
    async Task EditAndApplyAsync(string from, string to, string text, Func<Task<bool>> isApplied)
    {
        await OpenAsync(Source);
        int offset = text.IndexOf(from, StringComparison.Ordinal);
        var selected = await Ide.InvokeAsync("od.editor.select", offset, from.Length);
        Assert.Contains(from, selected.ToString());
        await Ide.InvokeAsync("od.editor.type-text", to, -1);
        await WaitAsync("Applying the edit", 120, async () => {
            await Ide.InvokeAsync("od.hot-reload.apply-command");
            await Task.Delay(1500, Token);
            return await isApplied();
        });
    }

    async Task OpenProjectAsync()
    {
        var opened = await Ide.InvokeAsync("od.open-solution", Project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
    }

    /// <summary>
    /// OD_CONTAINER_ENGINE names another engine than Apple's, as the Containers window lists it ("Podman", "Docker (orbstack)"). It has
    /// the image too, and it sees this computer's folders.
    /// </summary>
    async Task ChooseEngineAsync()
    {
        if (Environment.GetEnvironmentVariable("OD_CONTAINER_ENGINE") is { Length: > 0 } engine)
            await ChooseEngineAsync(engine);
    }

    async Task ChooseEngineAsync(string engine)
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.ContainerManager.ShowContainersCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        string engineWindow = Containers.Replace("ContainersTool", "EngineTool");
        int index = 0;
        await WaitAsync("Choosing " + engine, 60, async () => {
            var list = await Ide.InvokeAsync("od.extension-tool-window.select", Containers, "EngineBox", index++);
            if (!list.TryGetProperty("count", out var count) || index >= count.GetInt32())
                index = 0;
            await Task.Delay(1000, Token);
            var name = await Ide.InvokeAsync("od.extension-tool-window.read", engineWindow, "EngineName");
            var footer = await Ide.InvokeAsync("od.extension-tool-window.read", Containers, "FooterText");
            return name.TryGetProperty("text", out var text) && text.GetString() == engine && footer.ToString().Contains(" containers (");
        });
    }

    [Fact]
    public async Task F5_InAContainer_AppliesAnEdit()
    {
        await OpenProjectAsync();
        await ChooseEngineAsync();
        await DebugAndEditAsync();
    }

    /// <summary>
    /// OD_CONTAINER_TOOL is a docker or podman that has the image and sees this computer's folders. The test adds it on the options page as
    /// a program that works only with the variable given there, so every command, the debugger's too, has to run with it.
    /// </summary>
    [Fact]
    public async Task F5_WithAnEngineAddedByHand_RunsItsProgramWithItsEnvironment()
    {
        string tool = Environment.GetEnvironmentVariable("OD_CONTAINER_TOOL") ?? "";
        Assert.SkipUnless(File.Exists(tool), "Set OD_CONTAINER_TOOL to the full path of a docker or podman.");
        string wrapper = Path.Combine(directory, "engine"), calls = Path.Combine(directory, "engine-calls");
        await File.WriteAllTextAsync(wrapper, $"""
            #!/bin/sh
            [ "$OD_TEST_ENGINE" = "a b" ] || {"{"} echo "$*" >> '{calls}.refused'; echo "OD_TEST_ENGINE is missing" >&2; exit 3; {"}"}
            echo "$*" >> '{calls}'
            exec '{tool}' "$@"

            """, Token);
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        await OpenProjectAsync();
        var saved = await Ide.InvokeAsync("od.options.extension-page-save", "ICSharpCode.ContainerManager.Settings", "ICSharpCode.ContainerManager.AddedEngines",
            JsonSerializer.Serialize(new[] { new { name = "Test engine", program = wrapper, environment = "OD_TEST_ENGINE=a b" } }));
        Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
        await ChooseEngineAsync("Test engine");
        await DebugAndEditAsync();
        Assert.Contains("--interpreter=vscode", await File.ReadAllTextAsync(calls, Token));
        Assert.False(File.Exists(calls + ".refused"), "Commands ran without the engine's environment.");
    }

    async Task DebugAndEditAsync()
    {
        var started = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/ToolBar/Debug", "Run");
        Assert.True(started.GetProperty("ran").GetBoolean(), started.ToString());
        await WaitAsync("The program's first text", 120, async () => (await DebugOutputAsync()).Contains("text-before"));
        await WaitAsync("Hot Reload", 60, SessionIsReadyAsync);
        Assert.Contains("ontainer", (await Ide.InvokeAsync("od.debug.targets")).ToString());

        await EditAndApplyAsync("text-before", "text-after", await File.ReadAllTextAsync(Source, Token), async () => (await DebugOutputAsync()).Contains("text-after"));
        await Ide.InvokeAsync("od.debug.stop");
    }

    async Task BuildAsync()
    {
        var built = await Ide.InvokeAsync("od.build-solution");
        Assert.True(built.GetProperty("success").GetBoolean(), built.ToString());
    }

    async Task RunContainerAsync(params string[] options)
    {
        string[] arguments = ["run", "-d", "--name", container, "-v", Deployed + ":/app", .. options, Image, "dotnet", "/app/ContainerLoop.dll"];
        var ran = await CliAsync(arguments);
        Assert.True(ran.ExitCode == 0, ran.Output);
        await WaitAsync("The container's first text", 30, () => LogsContainAsync("text-before"));
    }

    /// <summary>Selects the test's container in the Containers window and clicks Attach Debugger.</summary>
    async Task AttachAsync()
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.ContainerManager.ShowContainersCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        int row = 0;
        await WaitAsync("Selecting the container", 60, async () => {
            await Ide.InvokeAsync("od.extension-tool-window.click", Containers, "RefreshButton");
            var list = await Ide.InvokeAsync("od.extension-tool-window.select", Containers, "ContainerList", -1);
            if (!list.TryGetProperty("count", out var count) || count.GetInt32() == 0)
                return false;
            await Ide.InvokeAsync("od.extension-tool-window.select", Containers, "ContainerList", row++ % count.GetInt32());
            await Task.Delay(700, Token);
            var details = await Ide.InvokeAsync("od.extension-tool-window.read", Containers.Replace("ContainersTool", "ContainerDetailsTool"), "DetailsText");
            return details.TryGetProperty("text", out var text) && (text.GetString() ?? "").Contains(container);
        });
        var clicked = await Ide.InvokeAsync("od.extension-tool-window.click", Containers, "AttachButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), clicked.ToString());
        await WaitAsync("Attaching", 90, async () => (await DebugOutputAsync()).Contains("Attached to ContainerLoop in " + container));
    }

    [Fact]
    public async Task Attach_ToAProgramStartedForIt_AppliesAnEdit()
    {
        await OpenProjectAsync();
        await BuildAsync();
        CopyOutput();
        await RunContainerAsync("-e", "DOTNET_MODIFIABLE_ASSEMBLIES=debug");
        await AttachAsync();
        await WaitAsync("Hot Reload", 60, SessionIsReadyAsync);
        Assert.Contains("Hot Reload enabled for ContainerLoop", await DebugOutputAsync());

        string source = await File.ReadAllTextAsync(Source, Token);
        await EditAndApplyAsync("text-before", "text-after", source, () => LogsContainAsync("text-after"));
        await EditAndApplyAsync("text-after", "text-third", source.Replace("text-before", "text-after"), () => LogsContainAsync("text-third"));
        await Ide.InvokeAsync("od.debug.stop");
    }

    [Theory]
    [InlineData(false, "DOTNET_MODIFIABLE_ASSEMBLIES=debug")]
    [InlineData(true, "is not the build")]
    public async Task Attach_WithoutHotReload_SaysWhy(bool otherBuild, string reason)
    {
        await OpenProjectAsync();
        await BuildAsync();
        CopyOutput();
        await RunContainerAsync(otherBuild ? ["-e", "DOTNET_MODIFIABLE_ASSEMBLIES=debug"] : []);
        if (otherBuild) {
            await File.WriteAllTextAsync(Source, (await File.ReadAllTextAsync(Source, Token)).Replace("text-before", "text-newer"), Token);
            await BuildAsync();
        }
        await AttachAsync();
        string output = await DebugOutputAsync();
        Assert.Contains("No Hot Reload: ", output);
        Assert.Contains(reason, output);
        Assert.False((await Ide.InvokeAsync("od.hot-reload.session")).GetProperty("active").GetBoolean());
        await Ide.InvokeAsync("od.debug.stop");
    }

    void CopyOutput()
    {
        Directory.CreateDirectory(Deployed);
        foreach (string file in Directory.GetFiles(Output))
            File.Copy(file, Path.Combine(Deployed, Path.GetFileName(file)), true);
    }
}
