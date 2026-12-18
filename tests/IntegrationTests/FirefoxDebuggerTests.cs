using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// F5 on a <c>"type": "firefox"</c> launch.json configuration of a folder workspace: the IDE's debugger hands it to the
/// add-in's DebugConfigurationProvider, which runs the vendored firefox-debugadapter with Node. The page stops at a
/// breakpoint with its locals, and Stop closes the debug browser. Needs an OpenDevelop with launch.json debug configuration
/// providers, Node, and a Firefox-family browser (Firefox, Developer Edition, Nightly, Zen or LibreWolf; FIREFOX_PATH picks
/// one); skips without the last two. The browser runs beside one you have open: the adapter starts its own instance with a
/// temporary <c>vscode-firefox-debug-profile-*</c> profile.
/// </summary>
public sealed class FirefoxDebuggerTests() : AddInTestBase("FirefoxDebugger", "FirefoxDebugger.addin")
{
    readonly string folder = Path.Combine(Directory.CreateTempSubdirectory("OpenDevelop-FirefoxDebug-").FullName, "firefox-page");
    readonly HashSet<int> before = DebugBrowsers().Select(p => p.Pid).ToHashSet();

    protected override Task<AddInIde> StartIdeAsync()
    {
        // The page folder is trusted, so F5 may run programs in it.
        string config = Directory.CreateTempSubdirectory("OpenDevelop-FirefoxDebug-config-").FullName;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(config, "workspace-trust.json"), JsonSerializer.Serialize(new {
            version = 1,
            trusted = new[] { new { path = folder, trustedAt = DateTime.UtcNow, source = "integration-test" } },
        }));
        return AddInIde.StartAsync(Package, config, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
    }

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null)
            await base.DisposeAsync();
        foreach (var (pid, _) in DebugBrowsers().Where(p => !before.Contains(p.Pid))) {
            try { using var process = Process.GetProcessById(pid); process.Kill(entireProcessTree: true); } catch (Exception) { }
        }
        try { Directory.Delete(Path.GetDirectoryName(folder)!, true); } catch (IOException) { }
    }

    [Fact]
    public async Task F5_OnAFirefoxConfiguration_StopsAtAPageBreakpoint_AndStopClosesTheBrowser()
    {
        Assert.SkipWhen(FindNode() is null, "Node is not on the PATH (or OD_NODE_BIN); the Firefox debug adapter runs with it.");
        string? browser = FindFirefox();
        Assert.SkipWhen(browser is null, "No Firefox-family browser is installed (or named by FIREFOX_PATH).");

        Directory.CreateDirectory(Path.Combine(folder, ".vscode"));
        // The browser comes from the add-in's own search; the configuration names none.
        File.WriteAllText(Path.Combine(folder, ".vscode", "launch.json"), """
            {
              "configurations": [
                { "type": "firefox", "request": "launch", "name": "Page in Firefox", "file": "${workspaceFolder}/index.html" }
              ]
            }
            """);
        File.WriteAllText(Path.Combine(folder, "index.html"), "<!DOCTYPE html><html><body><p>page</p><script src=\"app.js\"></script></body></html>\n");
        // A timer, not the script's first run: the adapter sets breakpoints after the page has started loading.
        string app = Path.Combine(folder, "app.js");
        File.WriteAllText(app, string.Join("\n",
            "var count = 0;",
            "function tick() {",
            "    var step = count + 1;",
            "    count = step;",                         // 4: breakpoint
            "    document.title = 'tick ' + count;",
            "}",
            "setInterval(tick, 300);",
            ""));

        var queued = await Ide.InvokeAsync("od.test.queue-dialog-answer", "folder", JsonSerializer.Serialize(new[] { folder }));
        Assert.True(queued.GetProperty("success").GetBoolean(), queued.ToString());
        var opened = await Ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace");
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
        await WaitUntilAsync(async () => (await Ide.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "firefox-page")).GetProperty("found").GetBoolean(),
            TimeSpan.FromSeconds(30), () => "The folder workspace did not open.");

        var set = await Ide.InvokeAsync("od.debug.set-breakpoint", app, 4);
        Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
        string clicked = "";
        await WaitUntilAsync(async () => (await Ide.InvokeAsync("od.toolbar.click", "Run")) is var r && (clicked = r.ToString()) != null
            && r.TryGetProperty("clicked", out var c) && c.GetBoolean(), TimeSpan.FromSeconds(15), () => "Run cannot be clicked: " + clicked);

        List<JsonElement> frames = [];
        await WaitUntilAsync(async () => (frames = await PadAsync("CallStackPad")).Count > 0
            && SamePath(Text(frames[0], "FilePath"), app) && frames[0].GetProperty("Line").GetInt32() == 4,
            TimeSpan.FromSeconds(90), () => "The page did not stop at app.js:4. Call stack: [" + string.Join(", ", frames) + "]");
        Assert.Contains(await PadAsync("LocalVarPad"), l => Text(l, "Name") == "step" && Text(l, "Value") == "1");
        Assert.Contains(DebugBrowsers(), p => !before.Contains(p.Pid));

        await WaitUntilAsync(async () => (await Ide.InvokeAsync("od.toolbar.click", "Stop")).TryGetProperty("clicked", out var c) && c.GetBoolean(),
            TimeSpan.FromSeconds(15), () => "Stop cannot be clicked.");
        await WaitUntilAsync(() => Task.FromResult(!DebugBrowsers().Any(p => !before.Contains(p.Pid))), TimeSpan.FromSeconds(30),
            () => "Stop left the debug browser running: " + string.Join("\n", DebugBrowsers().Where(p => !before.Contains(p.Pid)).Select(p => p.Pid + " " + p.CommandLine)));
        Assert.DoesNotContain("Could not debug", Ide.Output);
    }

    async Task<List<JsonElement>> PadAsync(string pad)
        => (await Ide.InvokeAsync("od.debug.pad-snapshot", pad)).GetProperty("items").EnumerateArray().ToList();

    async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, Func<string> describe)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await condition()) {
            if (DateTime.UtcNow > deadline)
                Assert.Fail(describe() + "\n" + Ide.Output);
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }
    }

    static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    static bool SamePath(string a, string b) => a.Length > 0 && string.Equals(Path.GetFullPath(a).Replace("/private/var/", "/var/"),
        Path.GetFullPath(b).Replace("/private/var/", "/var/"), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    // The adapter's debug browser: its temporary profile is named after the VS Code extension the adapter comes from.
    static List<(int Pid, string CommandLine)> DebugBrowsers()
    {
        if (OperatingSystem.IsWindows())
            return [];
        var ps = Process.Start(new ProcessStartInfo("ps", "-ax -o pid=,command=") { RedirectStandardOutput = true, UseShellExecute = false })!;
        string text = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit();
        return text.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("vscode-firefox-debug-profile", StringComparison.Ordinal) && !l.Contains(" ps ", StringComparison.Ordinal))
            .Select(l => (int.Parse(l[..l.IndexOf(' ')]), l[(l.IndexOf(' ') + 1)..])).ToList();
    }

    static string? FindNode()
    {
        if (Environment.GetEnvironmentVariable("OD_NODE_BIN") is { Length: > 0 } node && File.Exists(node))
            return node;
        string name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(d => d.Length > 0).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
    }

    static string? FindFirefox()
    {
        if (Environment.GetEnvironmentVariable("FIREFOX_PATH") is { Length: > 0 } chosen && File.Exists(chosen))
            return chosen;
        string[] candidates = OperatingSystem.IsMacOS()
            ? ["/Applications/Firefox.app/Contents/MacOS/firefox", "/Applications/Firefox Developer Edition.app/Contents/MacOS/firefox",
               "/Applications/Firefox Nightly.app/Contents/MacOS/firefox", "/Applications/Zen.app/Contents/MacOS/zen", "/Applications/LibreWolf.app/Contents/MacOS/librewolf"]
            : OperatingSystem.IsWindows()
            ? [@"C:\Program Files\Mozilla Firefox\firefox.exe", @"C:\Program Files\Zen Browser\zen.exe", @"C:\Program Files\LibreWolf\librewolf.exe"]
            : ["/usr/bin/firefox", "/usr/bin/firefox-esr", "/usr/bin/zen-browser", "/usr/bin/librewolf", "/snap/bin/firefox"];
        return candidates.FirstOrDefault(File.Exists);
    }
}
