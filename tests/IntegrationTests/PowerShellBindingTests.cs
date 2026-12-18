using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The PowerShell Binding without PowerShell: a script opens with its highlighting, and the Error List says how to install
/// PowerShell. OD_PWSH_BIN names a missing file, which the add-in takes as the only candidate, so a pwsh on this machine is
/// not used.
/// </summary>
public sealed class PowerShellBindingTests() : AddInTestBase("PowerShellBinding", "PowerShellBinding.addin")
{
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-PowerShell-").FullName;

    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_PWSH_BIN"] = Path.Combine(directory, "missing", "pwsh"),
    });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    [Fact]
    public async Task WithoutPowerShell_TheErrorListSaysHowToInstallIt()
    {
        string path = Path.Combine(directory, "build.ps1");
        await File.WriteAllTextAsync(path, "Write-Output 'hello'\n", TestContext.Current.CancellationToken);
        await OpenAsync(path);
        string last = "";
        for (int i = 0; i < 100; i++) {
            last = (await Ide.InvokeAsync("od.error-list")).ToString();
            if (last.Contains("7.4.6 or later (pwsh)", StringComparison.Ordinal)) break;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Contains("7.4.6 or later (pwsh)", last);
        Assert.Contains("learn.microsoft.com/powershell", last);
        Assert.DoesNotContain("at OpenDevelop.PowerShellBinding.", Ide.Output);
    }
}

/// <summary>
/// The bundled PowerShell Editor Services, run by the pwsh installed on this machine (skipped when there is none).
/// </summary>
public sealed class PowerShellServerTests() : AddInTestBase("PowerShellBinding", "PowerShellBinding.addin")
{
    const string Source = """
        function Get-Thing {
            param([string]$Name)
            $unused = 5
            Write-Host "Hello $Name"
        }
        gci .
        Get-Thing -Name x

        """;

    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-PowerShellServer-").FullName;

    public override async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(FindPwsh() != null, "No pwsh on the PATH.");
        await base.InitializeAsync();
    }

    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_PWSH_BIN"] = FindPwsh(),
    });

    static string? FindPwsh()
    {
        string name = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder.Trim('"'), name)).FirstOrDefault(File.Exists);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null) await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    async Task<string> WaitAsync(string what, Func<Task<string>> read, Func<string, bool> done)
    {
        string last = "";
        for (int i = 0; i < 300; i++) {
            last = await read();
            if (done(last)) return last;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"{what}: {last}\n{Ide.Output}");
        return last;
    }

    [Fact]
    public async Task ScriptAnalyzer_Completion_HoverAndDefinition_WorkWithEditorServices()
    {
        string path = Path.Combine(directory, "build.ps1");
        await File.WriteAllTextAsync(path, Source.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        await OpenAsync(path);

        // PSScriptAnalyzer, bundled with the server, reports the unused variable and the alias.
        string list = await WaitAsync("script analyzer", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
            r => r.Contains("PSUseDeclaredVarsMoreThanAssignments", StringComparison.Ordinal));
        Assert.Contains("PSAvoidUsingCmdletAliases", list);
        Assert.DoesNotContain("7.4.6 or later", list);

        // The alias after "gci" (line 6, column 4) completes to itself, described by its command.
        await WaitAsync("completion", async () => (await Ide.InvokeAsync("od.completions", path, 6, 4)).ToString(),
            r => r.Contains("Get-ChildItem", StringComparison.Ordinal));

        Assert.Contains("Write-Host", (await Ide.InvokeAsync("od.quick-info", path, 4, 7)).ToString());
        var definition = (await Ide.InvokeAsync("od.go-to-definition", path, 7, 3)).GetProperty("targets")[0];
        Assert.Equal(1, definition.GetProperty("line").GetInt32());
    }

    /// <summary>
    /// Format Document keeps the usual PowerShell style: the IDE tells the server its settings, without which every
    /// formatting option is off and open braces move onto lines of their own.
    /// </summary>
    [Fact]
    public async Task FormatDocument_KeepsBracesOnTheirLine()
    {
        string path = Path.Combine(directory, "format.ps1");
        await File.WriteAllTextAsync(path, "function Get-X {\n    param($a,$b)\n    if ($a -gt 1) {\n        $c=$a+$b\n    } else { $c = 0 }\n    return $c\n}\n",
            TestContext.Current.CancellationToken);
        await OpenAsync(path);

        string edits = await WaitAsync("formatting", async () => (await Ide.InvokeAsync("od.format", path)).ToString(),
            r => r.Contains("newText", StringComparison.Ordinal));
        string formatted = string.Concat((await Ide.InvokeAsync("od.format", path)).GetProperty("edits").EnumerateArray()
            .Select(e => e.GetProperty("newText").GetString()));
        // The indentation is the editor's (tabs or spaces); the braces and spacing are the server's.
        Assert.Contains("function Get-X {\n", formatted);
        Assert.Contains("if ($a -gt 1) {\n", formatted);
        Assert.DoesNotContain("\n{", formatted);
        Assert.Contains("param($a, $b)", formatted);
        Assert.Contains("$c = $a + $b", formatted);
        Assert.Contains("else { $c = 0 }", formatted);
    }

    /// <summary>
    /// Debug PowerShell Script: the script runs in a debug console in the terminal, the IDE's debugger stops at the breakpoint
    /// and shows the locals, evaluates, steps and runs to the end, and the console then exits, leaving the output in its tab.
    /// </summary>
    [Fact]
    public async Task DebugScript_StopsStepsAndEndsInTheTerminal()
    {
        string path = Path.Combine(directory, "debug.ps1");
        const string Script = """
            function Add-Two($a, $b) {
                $total = $a + $b
                return $total
            }
            $result = Add-Two 2 3
            Write-Output "result $result"

            """;
        await File.WriteAllTextAsync(path, Script.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        await OpenAsync(path);
        Assert.True((await Ide.InvokeAsync("od.debug.set-breakpoint", path, 2)).GetProperty("success").GetBoolean());
        try {
            var run = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "DebugPowerShellScript");
            Assert.True(run.GetProperty("ran").GetBoolean(), run.ToString());

            var state = await Ide.InvokeAsync("od.debug.external", 60);
            Assert.True(state.GetProperty("paused").GetBoolean(), state + "\n" + Ide.Output);
            var frames = state.GetProperty("frames");
            Assert.Equal(2, frames[0].GetProperty("line").GetInt32());
            Assert.Equal(path, frames[0].GetProperty("file").GetString());
            Assert.Contains(frames.EnumerateArray(), frame => frame.GetProperty("name").GetString() == "Add-Two");
            // PowerShell Editor Services' Local scope, not its Auto selection.
            Assert.Contains(state.GetProperty("locals").EnumerateArray(), local => local.GetProperty("name").GetString() == "$a" && local.GetProperty("value").GetString() == "2");
            Assert.EndsWith("5", (await Ide.InvokeAsync("od.debug.console-eval", "$a + $b")).GetProperty("text").GetString()!.Trim());

            Assert.True((await Ide.InvokeAsync("od.debug.external-command", "stepover")).GetProperty("success").GetBoolean());
            await WaitAsync("the step", async () => (await Ide.InvokeAsync("od.debug.external", 30)).ToString(),
                r => r.Contains("\"$total\"", StringComparison.Ordinal));

            Assert.True((await Ide.InvokeAsync("od.debug.external-command", "continue")).GetProperty("success").GetBoolean());
            // A query that meets the session as it closes is told so, which is an end too.
            await WaitAsync("the end of the session", async () => {
                try {
                    return (await Ide.InvokeAsync("od.debug.external")).ToString();
                } catch (InvalidOperationException ex) when (ex.Message.Contains("The debug session ended", StringComparison.Ordinal)) {
                    return "\"active\":false";
                }
            }, r => r.Contains("\"active\":false", StringComparison.Ordinal));
        } finally {
            try { await Ide.InvokeAsync("od.debug.external-command", "stop"); } catch (Exception) { }
        }
        // The output is the console's, and the console exits once the session has ended.
        string text = await WaitAsync("the console to exit", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
            r => r.Contains("Process exited", StringComparison.Ordinal));
        Assert.Contains("result 5", text);
        Assert.Contains("Debug debug.ps1", (await Ide.InvokeAsync("od.terminal.list")).ToString());
        Assert.DoesNotContain("at OpenDevelop.PowerShellBinding.", Ide.Output);
    }

    [Fact]
    public async Task RunScript_SavesItAndRunsItInTheTerminal_InItsFolder()
    {
        string folder = Directory.CreateDirectory(Path.Combine(directory, "my scripts")).FullName;
        string path = Path.Combine(folder, "hello.ps1");
        // The folder's own name: the full temporary path wraps in the terminal, and macOS may report it under /private.
        await File.WriteAllTextAsync(path, "Write-Output \"ran in $(Split-Path -Leaf $PWD)\"\n", TestContext.Current.CancellationToken);
        await OpenAsync(path);
        // An unsaved edit is saved before the run.
        await Ide.InvokeAsync("od.editor.type-text", "Write-Output 'edited'\n", 0);

        var run = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "RunPowerShellScript");
        Assert.True(run.GetProperty("ran").GetBoolean(), run.ToString());

        string text = await WaitAsync("script output", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
            r => r.Contains("Process exited with code 0", StringComparison.Ordinal));
        Assert.Contains("edited", text);
        Assert.Contains("ran in my scripts", text);
        Assert.StartsWith("Write-Output 'edited'", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("hello.ps1", (await Ide.InvokeAsync("od.terminal.list")).ToString());
    }

    [Fact]
    public async Task RunSelection_F8RunsTheLineOrTheSelection_InOneSession()
    {
        string path = Path.Combine(directory, "selection.ps1");
        const string script = "$n = 5; \"n is $n\"\nif ($n -gt 3) {\n    $msg = \"big $n\"\n}\nelse {\n    $msg = 'small'\n}\n\"msg: $msg\"\n";
        await File.WriteAllTextAsync(path, script, TestContext.Current.CancellationToken);
        await OpenAsync(path);

        async Task PressF8(int start, int length)
        {
            await OpenAsync(path);
            var selected = await Ide.InvokeAsync("od.editor.select", start, length);
            Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
            // F8 is Build Solution too: in a PowerShell file the selection's command is the one that runs.
            var pressed = await Ide.InvokeAsync("od.keybindings.invoke", "F8");
            Assert.True(pressed.GetProperty("executed").GetBoolean(), pressed.ToString());
        }
        Task<string> TerminalShows(string what) => WaitAsync(what, async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
            r => r.Contains(what, StringComparison.Ordinal));

        // No selection: the caret's line, which starts the session.
        await PressF8(2, 0);
        await TerminalShows("n is 5");
        // Several lines run as one piece (an if with its else), in the same session: $n is still there.
        int start = script.IndexOf("if", StringComparison.Ordinal);
        int end = script.IndexOf('}', script.IndexOf("else", StringComparison.Ordinal)) + 1;
        await PressF8(start, end - start);
        await PressF8(script.LastIndexOf("msg", StringComparison.Ordinal), 0);
        await TerminalShows("msg: big 5");

        var sessions = (await Ide.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray();
        Assert.Single(sessions, s => s.GetProperty("name").GetString() == "PowerShell");
    }
}
