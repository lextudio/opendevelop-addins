using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>What the two Aspire test classes share: the window, the dialogs, and a work folder.</summary>
public abstract class AspireTestBase() : AddInTestBase("Aspire", "Aspire.addin")
{
    protected const string Window = "ICSharpCode.Aspire.AspireToolWindow";
    protected static CancellationToken Cancel => TestContext.Current.CancellationToken;
    protected string Work { get; } = Directory.CreateTempSubdirectory("od-aspire-it-").FullName;

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(Work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    protected async Task ShowWindowAsync()
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.Aspire.ShowAspireCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
    }

    protected async Task<string> ReadWindowAsync(string element, Func<string, bool> ready, TimeSpan? limit = null)
    {
        var deadline = DateTime.UtcNow + (limit ?? TimeSpan.FromSeconds(30));
        JsonElement read = default;
        while (DateTime.UtcNow < deadline) {
            read = await Ide.InvokeAsync("od.extension-tool-window.read", Window, element);
            if (read.GetProperty("success").GetBoolean() && read.GetProperty("text").GetString() is { } text && ready(text))
                return text;
            await Task.Delay(200, Cancel);
        }
        var footer = await Ide.InvokeAsync("od.extension-tool-window.read", Window, "FooterText");
        Assert.Fail($"{element} never showed the expected text: {read}; the footer says {footer}");
        return "";
    }

    protected async Task ClickAsync(string element, TimeSpan? limit = null)
    {
        JsonElement clicked = default;
        for (var deadline = DateTime.UtcNow + (limit ?? TimeSpan.FromSeconds(20)); DateTime.UtcNow < deadline; await Task.Delay(300, Cancel)) {
            clicked = await Ide.InvokeAsync("od.extension-tool-window.click", Window, element);
            if (clicked.TryGetProperty("executed", out var executed) && executed.GetBoolean())
                return;
        }
        Assert.Fail($"{element} did not run: {clicked}");
    }

    protected async Task AcceptDialogAsync(string title, string element, params (string Box, string Text)[] values)
    {
        JsonElement read = default;
        for (int i = 0; i < 150; i++) {
            read = await Ide.InvokeAsync("od.extension-dialog.read", element);
            if (read.GetProperty("success").GetBoolean() && read.TryGetProperty("shown", out var shown) && shown.GetBoolean())
                break;
            await Task.Delay(200, Cancel);
        }
        Assert.True(read.TryGetProperty("title", out var actual), "No dialog was shown: " + read);
        Assert.Equal(title, actual.GetString());
        foreach (var (box, text) in values) {
            var set = await Ide.InvokeAsync("od.extension-dialog.set-text", box, text);
            Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
        }
        var ok = await Ide.InvokeAsync("od.extension-dialog.click", "OKButton");
        Assert.True(ok.GetProperty("executed").GetBoolean(), ok.ToString());
    }
}

/// <summary>The Aspire add-in in the installed IDE with a shell script standing in for the Aspire CLI (Linux and macOS).</summary>
public sealed class AspireTests : AspireTestBase
{
    protected override Task<AddInIde> StartIdeAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The canned aspire is a shell script.");
        var aspire = Path.Combine(Work, "aspire");
        File.WriteAllText(aspire, "#!/bin/sh\necho 17.0.2+abc\n");
        File.SetUnixFileMode(aspire, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> { ["OD_ASPIRE"] = aspire });
    }

    [Fact]
    public async Task Aspire_ShowsTheCliFound_AndThatNoAppHostIsOpen()
    {
        await ShowWindowAsync();
        var status = await ReadWindowAsync("StatusText", t => t.Contains("Aspire CLI: 17.0.2 "));
        Assert.Contains("AppHost: none in this solution", status);
        var run = await Ide.InvokeAsync("od.extension-tool-window.click", Window, "RunButton");
        Assert.False(run.TryGetProperty("executed", out var executed) && executed.GetBoolean(), "Run must be disabled without an AppHost.");
    }

    [Fact]
    public async Task Aspire_ProjectMenu_AddsThatProjectToAnOlderAppHost_WithAProjectReference()
    {
        foreach (var name in new[] { "Shop.Api", "Shop.Web" }) {
            var folder = Directory.CreateDirectory(Path.Combine(Work, name)).FullName;
            File.WriteAllText(Path.Combine(folder, name + ".csproj"), """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""");
        }
        var host = Directory.CreateDirectory(Path.Combine(Work, "Shop.AppHost")).FullName;
        var hostProject = Path.Combine(host, "Shop.AppHost.csproj");
        File.WriteAllText(hostProject, """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><IsAspireHost>true</IsAspireHost></PropertyGroup></Project>""");
        var program = Path.Combine(host, "Program.cs");
        File.WriteAllText(program, "var builder = DistributedApplication.CreateBuilder(args);\nbuilder.Build().Run();\n");
        var solution = Path.Combine(Work, "Shop.slnx");
        File.WriteAllText(solution, """<Solution><Project Path="Shop.AppHost/Shop.AppHost.csproj" /><Project Path="Shop.Api/Shop.Api.csproj" /><Project Path="Shop.Web/Shop.Web.csproj" /></Solution>""");
        var opened = await Ide.InvokeAsync("od.open-solution", solution);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
        await Ide.InvokeAsync("od.show-pad", "Projects");

        var menu = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "ICSharpCode.Aspire.AddAspireToProjectCommand", "Shop.Web");
        Assert.True(menu.GetProperty("started").GetBoolean(), menu.ToString());
        await AcceptDialogAsync("Add Aspire Support", "NoteText");
        for (int i = 0; i < 100 && !File.ReadAllText(hostProject).Contains("Shop.Web.csproj"); i++)
            await Task.Delay(200, Cancel);
        Assert.Contains("Shop.Web.csproj", File.ReadAllText(hostProject));
        Assert.DoesNotContain("Shop.Api", File.ReadAllText(hostProject));
        Assert.Equal("var builder = DistributedApplication.CreateBuilder(args);\nvar web = builder.AddProject<Projects.Shop_Web>(\"web\");\n\nbuilder.Build().Run();\n", File.ReadAllText(program));
    }
}

/// <summary>
/// The whole journey in the installed IDE with a real Aspire CLI (OD_ASPIRE names it), the .NET SDK and no container runtime. Each
/// test takes a minute or two; they are skipped without OD_ASPIRE.
/// </summary>
public sealed class AspireJourneyTests : AspireTestBase
{
    static readonly TimeSpan Slow = TimeSpan.FromMinutes(4);
    static string? RealAspire => Environment.GetEnvironmentVariable("OD_ASPIRE") is { Length: > 0 } path && File.Exists(path) ? path : null;
    bool running;

    protected override Task<AddInIde> StartIdeAsync()
    {
        Assert.SkipWhen(RealAspire == null, "OD_ASPIRE does not name a real Aspire CLI.");
        return AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> { ["OD_ASPIRE"] = RealAspire });
    }

    public override async ValueTask DisposeAsync()
    {
        // A test that failed half way must not leave an AppHost and its services behind.
        if (running)
            try {
                await Ide.InvokeAsync("od.workbench.invoke-shortcut", "shift+f5");
                await Ide.InvokeAsync("od.extension-tool-window.click", Window, "StopButton");
                await ReadWindowAsync("StatusText", t => t.Contains("Not running"), TimeSpan.FromSeconds(40));
            } catch (Exception ex) { TestContext.Current.AddWarning("The AppHost may still run: " + ex.Message); }
        await base.DisposeAsync();
    }

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; } finally { listener.Stop(); }
    }

    void WriteWebProject(string name, int port)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Work, name)).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(folder, "Program.cs"), """
            var app = WebApplication.CreateBuilder(args).Build();
            app.MapGet("/", () => {
                var answer = "hello";
                return answer;
            });
            app.Run();
            """);
        Directory.CreateDirectory(Path.Combine(folder, "Properties"));
        File.WriteAllText(Path.Combine(folder, "Properties", "launchSettings.json"),
            $$"""{"profiles":{"http":{"commandName":"Project","applicationUrl":"http://localhost:{{port}}","environmentVariables":{"ASPNETCORE_ENVIRONMENT":"Development" } } } }""");
    }

    /// <summary>A solution with two services, opened, and an AppHost for them made with the solution's menu.</summary>
    async Task<(int ApiPort, int WebPort)> AddAspireAsync()
    {
        int apiPort = FreePort(), webPort = FreePort();
        WriteWebProject("Shop.Api", apiPort);
        WriteWebProject("Shop.Web", webPort);
        var solution = Path.Combine(Work, "Shop.slnx");
        File.WriteAllText(solution, """<Solution><Project Path="Shop.Api/Shop.Api.csproj" /><Project Path="Shop.Web/Shop.Web.csproj" /></Solution>""");
        var opened = await Ide.InvokeAsync("od.open-solution", solution);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
        await Ide.InvokeAsync("od.show-pad", "Projects");
        await ShowWindowAsync();
        await ReadWindowAsync("StatusText", t => t.Contains("Aspire CLI: ") && !t.Contains("not found"));

        // The solution's menu offers both projects; the AppHost is created, filled, added to the solution and made the startup project.
        var menu = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", "Solution", "ICSharpCode.Aspire.AddAspireToSolutionCommand");
        Assert.True(menu.GetProperty("started").GetBoolean(), menu.ToString());
        await AcceptDialogAsync("Add Aspire Support", "NoteText");
        JsonElement status = default;
        for (var deadline = DateTime.UtcNow + Slow; DateTime.UtcNow < deadline; await Task.Delay(500, Cancel)) {
            status = await Ide.InvokeAsync("od.solution.status");
            if (status.GetProperty("startupProject").GetString() == "Shop.AppHost") break;
        }
        Assert.Equal("Shop.AppHost", status.GetProperty("startupProject").GetString());
        var program = await File.ReadAllTextAsync(Path.Combine(Work, "Shop.AppHost", "AppHost.cs"), Cancel);
        Assert.Contains("AddDotnetProject(\"api\", \"../Shop.Api/Shop.Api.csproj\")", program);
        Assert.Contains("AddDotnetProject(\"web\", \"../Shop.Web/Shop.Web.csproj\")", program);
        Assert.Contains("Shop.AppHost", await File.ReadAllTextAsync(solution, Cancel));
        await ReadWindowAsync("StatusText", t => t.Contains("AppHost: Shop.AppHost"));
        return (apiPort, webPort);
    }

    async Task WaitForBreakAsync(string file)
    {
        JsonElement location = default;
        for (int i = 0; i < 200; i++) {
            location = await Ide.InvokeAsync("od.debug.location");
            if (location.ToString().Contains(file)) return;
            await Task.Delay(200, Cancel);
        }
        Assert.Contains(file, location.ToString());
    }

    async Task PressAsync(string gesture)
    {
        var pressed = await Ide.InvokeAsync("od.workbench.invoke-shortcut", gesture);
        Assert.True(pressed.GetProperty("success").GetBoolean(), pressed.ToString());
    }

    async Task<bool> IsDebuggingAsync() => (await Ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean();

    async Task RestartAsync(string resource)
    {
        var info = new System.Diagnostics.ProcessStartInfo(RealAspire!, ["resource", resource, "restart", "--apphost", Path.Combine(Work, "Shop.AppHost", "Shop.AppHost.csproj"), "--non-interactive", "--nologo"])
            { RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = System.Diagnostics.Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(Cancel);
        var error = process.StandardError.ReadToEndAsync(Cancel);
        await process.WaitForExitAsync(Cancel);
        Assert.True(process.ExitCode == 0, await output + await error);
    }

    /// <summary>Shift+F5 ends the AppHost and both services.</summary>
    async Task StopWithShiftF5Async(HttpClient http, params int[] ports)
    {
        await PressAsync("shift+f5");
        await ReadWindowAsync("StatusText", t => t.Contains("Not running"), TimeSpan.FromSeconds(60));
        foreach (var port in ports)
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetStringAsync($"http://localhost:{port}/", Cancel));
        Assert.False(await IsDebuggingAsync());
        running = false;
    }

    [Fact]
    public async Task Aspire_F5_DebugsTheServiceWithABreakpoint_RunsTheOther_AndStopEndsAll()
    {
        var (apiPort, webPort) = await AddAspireAsync();
        var breakpoint = await Ide.InvokeAsync("od.debug.set-breakpoint", Path.Combine(Work, "Shop.Api", "Program.cs"), 3);
        Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
        running = true;
        await PressAsync("f5");
        await ReadWindowAsync("FooterText", t => t.Contains("The debugger runs Shop.Api"), Slow);
        await ReadWindowAsync("StatusText", t => t.Contains("   Running"), Slow);

        // The web service answers while the api is held at its breakpoint.
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{webPort}/"));
        var request = WaitForAsync(http, $"http://localhost:{apiPort}/");
        await WaitForBreakAsync("Program.cs");
        Assert.Equal("hello", await http.GetStringAsync($"http://localhost:{webPort}/", Cancel));
        await Ide.InvokeAsync("od.debug.clear-breakpoints");
        await PressAsync("f5");
        Assert.Equal("hello", await request);

        // Restarted, as the window's Restart and the dashboard do it, the service is debugged again.
        await RestartAsync("api");
        breakpoint = await Ide.InvokeAsync("od.debug.set-breakpoint", Path.Combine(Work, "Shop.Api", "Program.cs"), 3);
        Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
        request = WaitForAsync(http, $"http://localhost:{apiPort}/");
        await WaitForBreakAsync("Program.cs");
        await Ide.InvokeAsync("od.debug.clear-breakpoints");
        await PressAsync("f5");
        Assert.Equal("hello", await request);

        var log = (await Ide.InvokeAsync("od.output-text", "Aspire")).GetProperty("text").GetString()!;
        Assert.Contains("login?t=...", log);
        Assert.DoesNotMatch("login\\?t=[0-9a-f]", log);
        await StopWithShiftF5Async(http, apiPort, webPort);

        // Again, without the debugger.
        running = true;
        await PressAsync("ctrl+f5");
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{apiPort}/"));
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{webPort}/"));
        Assert.False(await IsDebuggingAsync());
        await ReadWindowAsync("StatusText", t => t.Contains("   Running"), Slow);
        await StopWithShiftF5Async(http, apiPort, webPort);
    }

    /// <summary>The programs being debugged: the debugger's Processes window.</summary>
    async Task<JsonElement[]> ProcessesAsync()
        => (await Ide.InvokeAsync("od.debug.pad-snapshot", "ProcessesPad")).GetProperty("items").EnumerateArray().ToArray();

    async Task WaitForProcessesAsync(string what, Func<JsonElement[], bool> ready, TimeSpan? limit = null)
    {
        JsonElement[] all = [];
        for (var deadline = DateTime.UtcNow + (limit ?? TimeSpan.FromSeconds(40)); DateTime.UtcNow < deadline; await Task.Delay(200, Cancel))
            if (ready(all = await ProcessesAsync())) return;
        Assert.Fail($"{what}: {string.Join(", ", all)}");
    }

    static bool IsStopped(JsonElement process) => process.GetProperty("IsStopped").GetBoolean();
    static bool IsCurrent(JsonElement process) => process.GetProperty("IsCurrent").GetBoolean();
    static string Name(JsonElement process) => process.GetProperty("Name").GetString()!;

    [Fact]
    public async Task Aspire_F5_DebugsBothServicesWithBreakpoints_AndRestartStartsTheAppAgain()
    {
        var (apiPort, webPort) = await AddAspireAsync();
        foreach (var service in new[] { "Shop.Api", "Shop.Web" })
            await Ide.InvokeAsync("od.debug.set-breakpoint", Path.Combine(Work, service, "Program.cs"), 3);
        running = true;
        await PressAsync("f5");
        await WaitForProcessesAsync("Both services should be debugged", all => all.Select(Name).Order().SequenceEqual(["Shop.Api", "Shop.Web"]), Slow);
        await ReadWindowAsync("StatusText", t => t.Contains("   Running"), Slow);

        // The api stops first and is shown; the web stops behind it and is shown when the api runs on.
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        var api = WaitForAsync(http, $"http://localhost:{apiPort}/");
        await WaitForProcessesAsync("The api should stop and be shown", all => all.Any(p => Name(p) == "Shop.Api" && IsStopped(p) && IsCurrent(p)));
        var web = WaitForAsync(http, $"http://localhost:{webPort}/");
        await WaitForProcessesAsync("Both should be stopped and the api shown", all => all.Length == 2 && all.All(IsStopped) && all.Any(p => Name(p) == "Shop.Api" && IsCurrent(p)));
        await PressAsync("f5");
        Assert.Equal("hello", await api);
        await WaitForProcessesAsync("The web should be shown", all => all.Any(p => Name(p) == "Shop.Web" && IsStopped(p) && IsCurrent(p)));
        Assert.Contains("Shop.Web", (await Ide.InvokeAsync("od.debug.location")).ToString());
        await PressAsync("f5");
        Assert.Equal("hello", await web);

        // Restart ends the AppHost and both services, and starts them again as F5 does.
        var before = (await ProcessesAsync()).Select(p => p.GetProperty("ID").GetString()).ToArray();
        var restarted = await Ide.InvokeAsync("od.debug.restart");
        Assert.True(restarted.GetProperty("success").GetBoolean(), restarted.ToString());
        await WaitForProcessesAsync("Both services should be debugged again",
            all => all.Length == 2 && all.All(p => p.GetProperty("ID").GetString() is { Length: > 0 } id && !before.Contains(id)), Slow);
        await ReadWindowAsync("StatusText", t => t.Contains("   Running"), Slow);
        await Ide.InvokeAsync("od.debug.delete-all-breakpoints");
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{apiPort}/"));
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{webPort}/"));
        await StopWithShiftF5Async(http, apiPort, webPort);
        Assert.Empty(await ProcessesAsync());
    }

    [Fact]
    public async Task Aspire_F5_DebugsTheAppHost_WhenOnlyItHasABreakpoint()
    {
        var (apiPort, webPort) = await AddAspireAsync();
        var program = Path.Combine(Work, "Shop.AppHost", "AppHost.cs");
        int line = Array.FindIndex(await File.ReadAllLinesAsync(program, Cancel), l => l.Contains(".Run()")) + 1;
        await Ide.InvokeAsync("od.debug.set-breakpoint", program, line);
        running = true;
        await PressAsync("f5");
        await ReadWindowAsync("FooterText", t => t.Contains("The debugger runs the AppHost"), Slow);
        await WaitForBreakAsync("AppHost.cs");
        await PressAsync("f5");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{apiPort}/"));
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{webPort}/"));
        await ReadWindowAsync("StatusText", t => t.Contains("   Running"), Slow);
        await StopWithShiftF5Async(http, apiPort, webPort);
    }

    [Fact]
    public async Task Aspire_AddToAnExistingSolution_Run_AttachTheDebugger_AndStop()
    {
        var (apiPort, _) = await AddAspireAsync();

        // Run the AppHost and wait until the api answers.
        running = true;
        await ClickAsync("RunButton");
        await ReadWindowAsync("StatusText", t => t.EndsWith("   Running"), Slow);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        Assert.Equal("hello", await WaitForAsync(http, $"http://localhost:{apiPort}/"));

        // Attach to the api (the first row) and stop at a breakpoint in its handler.
        var apiSource = Path.Combine(Work, "Shop.Api", "Program.cs");
        var breakpoint = await Ide.InvokeAsync("od.debug.set-breakpoint", apiSource, 3);
        Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
        var selected = await Ide.InvokeAsync("od.extension-tool-window.select", Window, "ResourceList", 0);
        Assert.Equal(2, selected.GetProperty("count").GetInt32());
        await ClickAsync("AttachButton");
        await ReadWindowAsync("FooterText", t => t.Contains("attached to api"), TimeSpan.FromSeconds(60));
        // A request that comes before the debugger has bound the breakpoint passes by it: ask again then.
        var request = http.GetStringAsync($"http://localhost:{apiPort}/", Cancel);
        for (int i = 0; i < 10 && await Task.WhenAny(request, Task.Delay(3000, Cancel)) == request; i++) {
            await Task.Delay(500, Cancel);
            request = http.GetStringAsync($"http://localhost:{apiPort}/", Cancel);
        }
        await WaitForBreakAsync("Program.cs");
        await Ide.InvokeAsync("od.debug.clear-breakpoints");
        await Ide.InvokeAsync("od.debug.continue");
        Assert.Equal("hello", await request);
        await Ide.InvokeAsync("od.debug.stop");

        await ClickAsync("StopButton");
        await ReadWindowAsync("StatusText", t => t.Contains("Not running"), TimeSpan.FromSeconds(60));
        running = false;
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetStringAsync($"http://localhost:{apiPort}/", Cancel));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Aspire_NewApp_CreatesAndOpensTheSolution_WithTheAppHostAsStartupProject(bool fromFileMenu)
    {
        await ShowWindowAsync();
        await ReadWindowAsync("StatusText", t => t.Contains("Aspire CLI: ") && !t.Contains("not found"));
        if (fromFileMenu) {
            // start-path returns at once, as a click does; invoke-path would hold the UI thread until the solution is open.
            var started = await Ide.InvokeAsync("od.menu.start-path", "/SharpDevelop/Workbench/MainMenu/File", "ICSharpCode.Aspire.NewAspireAppCommand");
            Assert.True(started.GetProperty("success").GetBoolean(), started.ToString());
        } else
            await ClickAsync("NewAppButton");
        await AcceptDialogAsync("New Aspire App", "NameBox", ("FolderBox", Work), ("NameBox", "Star"));
        await ReadWindowAsync("StatusText", t => t.Contains("AppHost: Star.AppHost"), Slow);
        var status = await Ide.InvokeAsync("od.solution.status");
        Assert.Equal("Star.AppHost", status.GetProperty("startupProject").GetString());
        Assert.True(File.Exists(Path.Combine(Work, "Star", "Star.AppHost", "AppHost.cs")));
    }

    static async Task<string> WaitForAsync(HttpClient http, string url)
    {
        for (var deadline = DateTime.UtcNow + Slow; ; await Task.Delay(1000, Cancel))
            try { return await http.GetStringAsync(url, Cancel); } catch (HttpRequestException) when (DateTime.UtcNow < deadline) { }
    }
}
