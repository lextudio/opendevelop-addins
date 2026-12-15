using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The whole Azure Functions journey in the installed IDE with a real Azure Functions Core Tools: create a project in the New
/// Project dialog, open it, add a function in the New Function dialog, and run it from the window in the integrated terminal and call
/// it over HTTP. It needs a real func (OD_FUNC names it) and the .NET SDK, takes a few minutes (every func init or new is about 30
/// seconds of CPU) and needs no Azure account. It is skipped without OD_FUNC or when port 7071 is taken.
/// </summary>
public sealed class AzureFunctionsJourneyTests() : AddInTestBase("AzureFunctions", "AzureFunctions.addin")
{
    const string Window = "ICSharpCode.AzureFunctions.AzureFunctionsToolWindow";
    static readonly TimeSpan Slow = TimeSpan.FromMinutes(4);

    readonly string workDirectory = Path.Combine(Path.GetTempPath(), "od-azf-journey-" + Guid.NewGuid().ToString("N"));

    static string? RealFunc => Environment.GetEnvironmentVariable("OD_FUNC") is { Length: > 0 } path && File.Exists(path) ? path : null;

    static string? RealAzurite => Environment.GetEnvironmentVariable("OD_AZURITE") is { Length: > 0 } path && File.Exists(path) ? path : null;

    static bool PortInUse(int port)
    {
        try { using var client = new TcpClient(); client.Connect("127.0.0.1", port); return true; } catch (SocketException) { return false; }
    }

    protected override Task<AddInIde> StartIdeAsync()
    {
        Assert.SkipWhen(RealFunc == null, "OD_FUNC does not name a real Azure Functions Core Tools.");
        Assert.SkipWhen(PortInUse(7071), "Port 7071 is in use.");
        Directory.CreateDirectory(workDirectory);
        // XDG_DATA_HOME moves Azurite's data folder (LocalApplicationData on Linux and macOS) into the test's own directory.
        return AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
            ["OD_FUNC"] = RealFunc, ["OD_AZURITE"] = RealAzurite, ["XDG_DATA_HOME"] = Path.Combine(workDirectory, "data") });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(workDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    async Task<string> ReadWindowAsync(string element, Func<string, bool> ready, TimeSpan? limit = null)
    {
        var deadline = DateTime.UtcNow + (limit ?? TimeSpan.FromSeconds(30));
        JsonElement read = default;
        while (DateTime.UtcNow < deadline) {
            read = await Ide.InvokeAsync("od.extension-tool-window.read", Window, element);
            if (read.GetProperty("success").GetBoolean() && read.GetProperty("text").GetString() is { } text && ready(text))
                return text;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"{element} never showed the expected text: {read}");
        return "";
    }

    async Task ClickAsync(string element)
    {
        var clicked = await Ide.InvokeAsync("od.extension-tool-window.click", Window, element);
        Assert.True(clicked.GetProperty("executed").GetBoolean(), $"{element} did not run: {clicked}");
    }

    /// <summary>Waits for the New Project / New Function dialog, fills the named boxes and presses OK.</summary>
    async Task FillDialogAsync(string title, params (string Box, string Text)[] values)
    {
        JsonElement read = default;
        for (int i = 0; i < 100; i++) {
            read = await Ide.InvokeAsync("od.extension-dialog.read", "NameBox");
            if (read.GetProperty("success").GetBoolean() && read.TryGetProperty("shown", out var shown) && shown.GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Equal(title, read.GetProperty("title").GetString());
        foreach (var (box, text) in values) {
            var set = await Ide.InvokeAsync("od.extension-dialog.set-text", box, text);
            Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
        }
        var ok = await Ide.InvokeAsync("od.extension-dialog.click", "OKButton");
        Assert.True(ok.GetProperty("executed").GetBoolean(), ok.ToString());
    }

    [Fact]
    public async Task AzureFunctions_CreateProject_AddFunction_Run_AndCallIt()
    {
        var cancel = TestContext.Current.CancellationToken;
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.AzureFunctions.ShowAzureFunctionsCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        var status = await ReadWindowAsync("StatusText", t => t.Contains("func: ") && !t.Contains("func: not found"));
        Assert.DoesNotContain("not found", status.Split("Azurite")[0]);

        // New Project...: the form fills in the folder, name, framework and the first function.
        await ClickAsync("NewProjectButton");
        await FillDialogAsync("New Azure Functions Project",
            ("FolderBox", workDirectory), ("NameBox", "JourneyApp"), ("FrameworkBox", "net10.0"), ("TemplateBox", "Http Trigger"));
        var projectFolder = Path.Combine(workDirectory, "JourneyApp");
        // A refused form or a failing func shows its message instead of "Created ...": stop waiting then, and fail with it.
        var created = await ReadWindowAsync("FooterText", t => t.Length > 0 && !t.StartsWith("Creating ") && !t.StartsWith("Create a project"), Slow);
        Assert.StartsWith("Created ", created);
        Assert.True(File.Exists(Path.Combine(projectFolder, "host.json")), "func init did not create host.json");
        Assert.True(File.Exists(Path.Combine(projectFolder, "Function1.cs")), "func new did not create Function1.cs");
        Assert.True(File.Exists(Path.Combine(projectFolder, "JourneyApp.csproj")));
        Assert.Contains("\"AzureWebJobsStorage\": \"UseDevelopmentStorage=true\"", File.ReadAllText(Path.Combine(projectFolder, "local.settings.json")));

        // The IDE opens the new project, as File > Open would.
        var opened = await Ide.InvokeAsync("od.open-solution", Path.Combine(projectFolder, "JourneyApp.csproj"));
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

        // New Function...: a second function in the open project.
        await ClickAsync("NewFunctionButton");
        await FillDialogAsync("New Function", ("TemplateBox", "Timer Trigger"), ("NameBox", "Tick"));
        var added = await ReadWindowAsync("FooterText", t => t.Length > 0 && !t.StartsWith("Adding ") && !t.StartsWith("Created "), Slow);
        Assert.StartsWith("Added ", added);
        Assert.True(File.Exists(Path.Combine(projectFolder, "Tick.cs")), "func new did not create Tick.cs");

        // Use Azurite Storage keeps a project made by func init pointing at the emulator.
        await ClickAsync("StorageButton");
        await ReadWindowAsync("FooterText", t => t.Contains("AzureWebJobsStorage now points at the Azurite emulator"));

        // Run: func start in the integrated terminal builds the project and serves the HTTP function.
        await ClickAsync("RunButton");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string? body = null;
        var deadline = DateTime.UtcNow + Slow;
        while (DateTime.UtcNow < deadline && body == null) {
            try {
                var response = await http.GetAsync("http://localhost:7071/api/Function1", cancel);
                if (response.IsSuccessStatusCode)
                    body = await response.Content.ReadAsStringAsync(cancel);
            } catch (HttpRequestException) { } catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { }
            if (body == null)
                await Task.Delay(1000, cancel);
        }
        var footer = (await Ide.InvokeAsync("od.extension-tool-window.read", Window, "FooterText")).ToString();
        Assert.True(body != null, "Function1 did not answer on port 7071. The window said: " + footer);
        Assert.Contains("Welcome to Azure Functions", body);
    }

    /// <summary>
    /// A project with storage-backed triggers needs a storage connection to start: with no Azurite listening, a real func start fails at startup
    /// with "Connection refused (127.0.0.1:10000)" (checked by hand, Core Tools 4.17.0). Start Azurite from the window,
    /// then run the project, and the host reports that it is running. It needs a real Azurite (OD_AZURITE) and ports 10000-10002.
    /// </summary>
    [Fact]
    public async Task AzureFunctions_StartAzurite_AndRunATimerFunctionAgainstIt()
    {
        Assert.SkipWhen(RealAzurite == null, "OD_AZURITE does not name a real Azurite.");
        Assert.SkipWhen(new[] { 10000, 10001, 10002 }.Any(PortInUse), "An Azurite port (10000-10002) is in use.");
        var cancel = TestContext.Current.CancellationToken;
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.AzureFunctions.ShowAzureFunctionsCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        var status = await ReadWindowAsync("StatusText", t => t.Contains("Azurite: found"));
        Assert.Contains("Azurite: found", status);

        await ClickAsync("NewProjectButton");
        await FillDialogAsync("New Azure Functions Project",
            ("FolderBox", workDirectory), ("NameBox", "TimerApp"), ("FrameworkBox", "net10.0"), ("TemplateBox", "Timer Trigger"));
        var created = await ReadWindowAsync("FooterText", t => t.Length > 0 && !t.StartsWith("Creating ") && !t.StartsWith("Create a project"), Slow);
        Assert.StartsWith("Created ", created);
        var projectFolder = Path.Combine(workDirectory, "TimerApp");
        Assert.Contains("class Function1", File.ReadAllText(Path.Combine(projectFolder, "Function1.cs")));
        Assert.Contains("TimerTrigger", File.ReadAllText(Path.Combine(projectFolder, "Function1.cs")));
        var opened = await Ide.InvokeAsync("od.open-solution", Path.Combine(projectFolder, "TimerApp.csproj"));
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

        // Start Azurite: its blob, queue and table ports open.
        await ClickAsync("AzuriteButton");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < deadline && !new[] { 10000, 10001, 10002 }.All(PortInUse))
            await Task.Delay(500, cancel);
        Assert.True(new[] { 10000, 10001, 10002 }.All(PortInUse), "Azurite did not open ports 10000-10002.");

        // Run: the host starts the timer function against Azurite and reports itself running.
        await ClickAsync("RunButton");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string? state = null;
        deadline = DateTime.UtcNow + Slow;
        while (DateTime.UtcNow < deadline && state == null) {
            try {
                var response = await http.GetAsync("http://localhost:7071/admin/host/status", cancel);
                if (response.IsSuccessStatusCode)
                    state = await response.Content.ReadAsStringAsync(cancel);
            } catch (HttpRequestException) { } catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { }
            if (state == null)
                await Task.Delay(1000, cancel);
        }
        Assert.True(state != null, "The host did not answer on port 7071.");
        using var doc = JsonDocument.Parse(state!);
        Assert.Equal("Running", doc.RootElement.GetProperty("state").GetString());
        Assert.False(doc.RootElement.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0, state);
    }
}
