using System.Text.Json;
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

    const string EditorMenu = "/SharpDevelop/ViewContent/TextEditor/ContextMenu";

    /// <summary>
    /// The editor's PowerShell commands answered by PowerShell Editor Services: Show PowerShell Help writes Get-Help of the
    /// command at the caret to the Output pad, and Expand PowerShell Aliases replaces the file's aliases.
    /// </summary>
    [Fact]
    public async Task ShowHelp_AndExpandAliases()
    {
        string path = Path.Combine(directory, "aliases.ps1");
        const string Text = "function Get-Total($a) { $a }\nGet-Total 1\ngci | % { $_.Name }\n";
        await File.WriteAllTextAsync(path, Text, TestContext.Current.CancellationToken);
        await OpenAsync(path);
        await WaitAsync("the server", async () => (await Ide.InvokeAsync("od.format", path)).ToString(),
            r => r.Contains("\"count\"", StringComparison.Ordinal) && !r.Contains("\"success\":false", StringComparison.Ordinal));

        int gci = Text.IndexOf("gci", StringComparison.Ordinal);
        Assert.True((await Ide.InvokeAsync("od.editor.select", gci + 1, 0)).GetProperty("success").GetBoolean());
        var help = await Ide.InvokeAsync("od.menu.invoke-path", EditorMenu, "ShowPowerShellHelp");
        Assert.True(help.GetProperty("ran").GetBoolean(), help.ToString());
        string shown = await WaitAsync("the help", async () => (await Ide.InvokeAsync("od.output-text", "PowerShell Help")).ToString(),
            r => r.Contains("SYNTAX", StringComparison.Ordinal));
        Assert.Contains("Get-ChildItem", shown);

        Assert.True((await Ide.InvokeAsync("od.editor.select", 0, 0)).GetProperty("success").GetBoolean());
        var expand = await Ide.InvokeAsync("od.menu.invoke-path", EditorMenu, "ExpandPowerShellAliases");
        Assert.True(expand.GetProperty("ran").GetBoolean(), expand.ToString());
        string expected = Text.Replace("gci | % {", "Get-ChildItem | ForEach-Object {", StringComparison.Ordinal);
        string selected = await WaitAsync("the expansion", async () => (await Ide.InvokeAsync("od.editor.select", 0, expected.Length)).ToString(),
            r => r.Contains("\"success\":true", StringComparison.Ordinal));
        Assert.Contains(JsonSerializer.Serialize(expected)[1..^1], selected);
    }

    /// <summary>Whether Pester 5 or later is installed for the pwsh on the PATH (the Pester tests need it).</summary>
    static bool PesterInstalled()
    {
        try {
            using var check = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("pwsh",
                ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "if (Get-Module -ListAvailable Pester | Where-Object Version -ge '5.0') { exit 0 } else { exit 1 }"]) {
                RedirectStandardOutput = true, RedirectStandardError = true });
            return check != null && check.WaitForExit(60_000) && check.ExitCode == 0;
        } catch (System.ComponentModel.Win32Exception) {
            return false;
        }
    }

    const string PesterTests = """
        BeforeAll { . $PSScriptRoot/Calc.ps1 }
        Describe 'Add' {
            It 'adds' {
                $sum = Add 1 2
                $sum | Should -Be 3
            }
            It 'fails' {
                Add 1 2 | Should -Be 4
            }
        }

        """;

    async Task<string> WritePesterFilesAsync()
    {
        string folder = Directory.CreateDirectory(Path.Combine(directory, "pester")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "Calc.ps1"), "function Add($a, $b) { $a + $b }\n", TestContext.Current.CancellationToken);
        string tests = Path.Combine(folder, "Calc.Tests.ps1");
        await File.WriteAllTextAsync(tests, PesterTests.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        return tests;
    }

    /// <summary>Run Pester Tests runs the It block at the caret in the terminal: one test passes and the other does not run.</summary>
    [Fact]
    public async Task RunPesterTests_RunsTheBlockAtTheCaret()
    {
        Assert.SkipUnless(PesterInstalled(), "Pester 5 or later is not installed.");
        string path = await WritePesterFilesAsync();
        await OpenAsync(path);
        Assert.True((await Ide.InvokeAsync("od.editor.select", PesterTests.IndexOf("$sum = Add", StringComparison.Ordinal), 0)).GetProperty("success").GetBoolean());

        var run = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "RunPesterTests");
        Assert.True(run.GetProperty("ran").GetBoolean(), run.ToString());
        string text = await WaitAsync("the tests", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
            r => r.Contains("Process exited", StringComparison.Ordinal) && r.Contains("Tests Passed", StringComparison.Ordinal));
        Assert.Contains("Tests Passed: 1", text);
        Assert.Contains("Failed: 0", text);
        Assert.Contains("NotRun: 1", text);
        var sessions = (await Ide.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray();
        Assert.Contains(sessions, session => session.ToString().Contains("Calc.Tests.ps1 \\u003E It adds", StringComparison.Ordinal)
            || session.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "Calc.Tests.ps1 > It adds"));
    }

    /// <summary>Debug Pester Tests stops at a breakpoint of the test file and shows its locals.</summary>
    [Fact]
    public async Task DebugPesterTests_StopsAtTheTestsBreakpoint()
    {
        Assert.SkipUnless(PesterInstalled(), "Pester 5 or later is not installed.");
        string path = await WritePesterFilesAsync();
        await OpenAsync(path);
        Assert.True((await Ide.InvokeAsync("od.debug.set-breakpoint", path, 5)).GetProperty("success").GetBoolean());
        Assert.True((await Ide.InvokeAsync("od.editor.select", PesterTests.IndexOf("$sum = Add", StringComparison.Ordinal), 0)).GetProperty("success").GetBoolean());
        try {
            var run = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "DebugPesterTests");
            Assert.True(run.GetProperty("ran").GetBoolean(), run.ToString());
            var state = await Ide.InvokeAsync("od.debug.external", 90);
            Assert.True(state.GetProperty("paused").GetBoolean(), state + "\n" + Ide.Output);
            var frames = state.GetProperty("frames");
            Assert.Equal(5, frames[0].GetProperty("line").GetInt32());
            Assert.Equal(path, frames[0].GetProperty("file").GetString());
            Assert.EndsWith("3", (await Ide.InvokeAsync("od.debug.console-eval", "$sum")).GetProperty("text").GetString()!.Trim());
            Assert.True((await Ide.InvokeAsync("od.debug.external-command", "continue")).GetProperty("success").GetBoolean());
            await WaitAsync("the end of the session", async () => {
                try {
                    return (await Ide.InvokeAsync("od.debug.external")).ToString();
                } catch (InvalidOperationException ex) when (ex.Message.Contains("The debug session ended", StringComparison.Ordinal)) {
                    return "\"active\":false";
                }
            }, r => r.Contains("\"active\":false", StringComparison.Ordinal));
        } finally {
            try { await Ide.InvokeAsync("od.debug.external-command", "stop"); } catch (Exception) { }
            await Ide.InvokeAsync("od.debug.clear-breakpoints", path);
        }
        string text = await WaitAsync("the console to exit", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
            r => r.Contains("Process exited", StringComparison.Ordinal));
        Assert.Contains("Tests Passed: 1", text);
    }

    const string OptionsPage = "OpenDevelop.PowerShellBinding.Settings";

    async Task SetOptionAsync(string setting, string value)
    {
        var saved = await Ide.InvokeAsync("od.options.extension-page-save", OptionsPage, setting, value);
        Assert.True(saved.GetProperty("success").GetBoolean() && saved.GetProperty("saved").GetBoolean(), saved.ToString());
    }

    /// <summary>
    /// Tools > Options > PowerShell shows its settings, and a change of the formatting style reaches the running server at
    /// once: Allman puts the braces on lines of their own, Custom puts them back.
    /// </summary>
    [Fact]
    public async Task Options_FormattingStyle_ReachesTheServerAtOnce()
    {
        var page = await Ide.InvokeAsync("od.options.extension-page", OptionsPage);
        Assert.True(page.GetProperty("success").GetBoolean(), page.ToString());
        string shown = page.ToString();
        foreach (string label in new[] { "PowerShell (pwsh)", "Script arguments", "Formatting style", "Check scripts with PSScriptAnalyzer" })
            Assert.Contains(label, shown);

        string path = Path.Combine(directory, "style.ps1");
        await File.WriteAllTextAsync(path, "function Get-Y {\n    if ($true) {\n        1\n    }\n}\n", TestContext.Current.CancellationToken);
        await OpenAsync(path);
        // Wait for the server to answer at all.
        await WaitAsync("the server", async () => (await Ide.InvokeAsync("od.format", path)).ToString(),
            r => r.Contains("\"count\"", StringComparison.Ordinal) && !r.Contains("\"success\":false", StringComparison.Ordinal));
        // The edits replace the whole document; the indentation is the editor's, the braces are the server's.
        static bool BraceOnItsOwnLine(string answer) => System.Text.RegularExpressions.Regex.IsMatch(answer, @"\\n(\\t| )*\{");
        try {
            await SetOptionAsync("PowerShellBinding.FormattingPreset", "Allman");
            await WaitAsync("Allman braces", async () => (await Ide.InvokeAsync("od.format", path)).ToString(), BraceOnItsOwnLine);
        } finally {
            await SetOptionAsync("PowerShellBinding.FormattingPreset", "Custom");
        }
        await WaitAsync("Custom again", async () => (await Ide.InvokeAsync("od.format", path)).ToString(),
            r => r.Contains("\"count\"", StringComparison.Ordinal) && !BraceOnItsOwnLine(r));
    }

    /// <summary>The script arguments of Options reach the script, read as PowerShell reads them.</summary>
    [Fact]
    public async Task RunScript_PassesTheScriptArgumentsOfOptions()
    {
        string path = Path.Combine(directory, "greet.ps1");
        await File.WriteAllTextAsync(path, "param($Name, [switch]$Loud)\nWrite-Output \"name=[$Name] loud=$Loud\"\n", TestContext.Current.CancellationToken);
        await OpenAsync(path);
        try {
            await SetOptionAsync("PowerShellBinding.ScriptArguments", "-Name 'a b' -Loud");
            var run = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "RunPowerShellScript");
            Assert.True(run.GetProperty("ran").GetBoolean(), run.ToString());
            string text = await WaitAsync("script output", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
                r => r.Contains("name=[", StringComparison.Ordinal));
            Assert.Contains("name=[a b] loud=True", text);
        } finally {
            await SetOptionAsync("PowerShellBinding.ScriptArguments", "");
        }
    }

    /// <summary>
    /// Debug PowerShell Script: the script runs in a debug console in the terminal, the IDE's debugger stops at the breakpoint
    /// and shows the locals, evaluates, steps and runs to the end, and the console then exits, leaving the output in its tab.
    /// The script arguments of Options reach the script.
    /// </summary>
    [Fact]
    public async Task DebugScript_StopsStepsAndEndsInTheTerminal()
    {
        string path = Path.Combine(directory, "debug.ps1");
        const string Script = """
            param($Extra)
            function Add-Two($a, $b) {
                $total = $a + $b
                return $total
            }
            $result = Add-Two 2 3
            Write-Output "result $result extra $Extra"

            """;
        await File.WriteAllTextAsync(path, Script.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        await OpenAsync(path);
        Assert.True((await Ide.InvokeAsync("od.debug.set-breakpoint", path, 3)).GetProperty("success").GetBoolean());
        await SetOptionAsync("PowerShellBinding.ScriptArguments", "-Extra 'x y'");
        try {
            var run = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "DebugPowerShellScript");
            Assert.True(run.GetProperty("ran").GetBoolean(), run.ToString());

            var state = await Ide.InvokeAsync("od.debug.external", 60);
            Assert.True(state.GetProperty("paused").GetBoolean(), state + "\n" + Ide.Output);
            var frames = state.GetProperty("frames");
            Assert.Equal(3, frames[0].GetProperty("line").GetInt32());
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
            await SetOptionAsync("PowerShellBinding.ScriptArguments", "");
        }
        // The output is the console's, and the console exits once the session has ended.
        string text = await WaitAsync("the console to exit", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
            r => r.Contains("Process exited", StringComparison.Ordinal));
        Assert.Contains("result 5 extra x y", text);
        Assert.Contains("Debug debug.ps1", (await Ide.InvokeAsync("od.terminal.list")).ToString());
        Assert.DoesNotContain("at OpenDevelop.PowerShellBinding.", Ide.Output);
    }

    /// <summary>
    /// A folder with a script and a C# file: Ctrl+F5 and F5 start the open script, with the arguments and variables of the
    /// launch profile chosen in the Debug menu, and the New File dialog's PowerShell Script starts the same way.
    /// </summary>
    [Fact]
    public async Task FolderWorkspace_F5AndCtrlF5StartTheOpenScript_WithItsLaunchProfile()
    {
        const string DebugMenu = "/SharpDevelop/Workbench/MainMenu/Debug", ProfileMenu = DebugMenu + "/FileBasedAppLaunchProfile";
        string folder = Directory.CreateDirectory(Path.Combine(directory, "tools")).FullName, script = Path.Combine(folder, "greet.ps1");
        await File.WriteAllTextAsync(Path.Combine(folder, "app.cs"), "#!/usr/bin/env dotnet\nConsole.WriteLine(\"the wrong file\");\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(script, "param($Name)\n$mode = $env:OD_MODE\nWrite-Output \"name=[$Name] mode=[$mode]\"\n", TestContext.Current.CancellationToken);
        async Task InvokeAsync(string id)
        {
            var run = await Ide.InvokeAsync("od.menu.invoke-path", DebugMenu, id);
            Assert.True(run.GetProperty("ran").GetBoolean(), id + ": " + run);
        }
        Assert.True((await Ide.InvokeAsync("od.test.queue-dialog-answer", "folder", JsonSerializer.Serialize(new[] { folder }))).GetProperty("success").GetBoolean());
        Assert.True((await Ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace")).GetProperty("success").GetBoolean());
        await WaitAsync("the folder", async () => (await Ide.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "tools")).ToString(),
            r => r.Contains("\"found\":true", StringComparison.Ordinal));
        await OpenAsync(script);
        await SetOptionAsync("PowerShellBinding.ScriptArguments", "-Name options");
        try {
            // Without launch settings: the arguments of Options.
            await InvokeAsync("RunWithoutDebugger");
            await WaitAsync("the script with the arguments of Options", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
                r => r.Contains("name=[options] mode=[]", StringComparison.Ordinal));

            await File.WriteAllTextAsync(Path.Combine(folder, "greet.run.json"), """
                { "profiles": {
                  "first": { "commandName": "Project", "commandLineArgs": "-Name 'a b'", "environmentVariables": { "OD_MODE": "one" } },
                  "second": { "commandName": "Project", "commandLineArgs": "-Name second", "environmentVariables": { "OD_MODE": "two" } }
                } }
                """, TestContext.Current.CancellationToken);
            await InvokeAsync("RunWithoutDebugger");
            await WaitAsync("the script with its first profile", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(),
                r => r.Contains("name=[a b] mode=[one]", StringComparison.Ordinal));

            Assert.True((await Ide.InvokeAsync("od.menu.click-built-item", ProfileMenu, "second")).GetProperty("clicked").GetBoolean());
            Assert.True((await Ide.InvokeAsync("od.debug.set-breakpoint", script, 3)).GetProperty("success").GetBoolean());
            await InvokeAsync("Run");
            var state = await Ide.InvokeAsync("od.debug.external", 60);
            Assert.True(state.GetProperty("paused").GetBoolean(), state + "\n" + Ide.Output);
            Assert.Equal(3, state.GetProperty("frames")[0].GetProperty("line").GetInt32());
            Assert.Contains(state.GetProperty("locals").EnumerateArray(), local => local.GetProperty("name").GetString() == "$mode" && local.GetProperty("value").GetString()!.Contains("two", StringComparison.Ordinal));
            Assert.EndsWith("\"second\"", (await Ide.InvokeAsync("od.debug.console-eval", "$Name")).GetProperty("text").GetString()!.Trim());
        } finally {
            try { await Ide.InvokeAsync("od.debug.external-command", "stop"); } catch (Exception) { }
            await SetOptionAsync("PowerShellBinding.ScriptArguments", "");
        }

        // New File > PowerShell Script.
        Assert.True((await Ide.InvokeAsync("od.new-item-dialog", folder)).GetProperty("started").GetBoolean());
        await WaitAsync("the templates", async () => (await Ide.InvokeAsync("od.new-template-dialog.status")).ToString(),
            r => r.Contains("PowerShell Script", StringComparison.Ordinal));
        var created = await Ide.InvokeAsync("od.new-item-dialog.create", "PowerShell Script", "Hello");
        await WaitAsync("the new script (" + created + ")", () => Task.FromResult(File.Exists(Path.Combine(folder, "Hello.ps1")) ? "there" : "missing"), r => r == "there");
        await WaitAsync("the new script's editor", async () => (await Ide.InvokeAsync("od.active-view")).ToString(), r => r.Contains("Hello.ps1", StringComparison.Ordinal));
        await InvokeAsync("RunWithoutDebugger");
        await WaitAsync("the new script", async () => (await Ide.InvokeAsync("od.terminal.text")).ToString(), r => r.Contains("Hello, World!", StringComparison.Ordinal));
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
