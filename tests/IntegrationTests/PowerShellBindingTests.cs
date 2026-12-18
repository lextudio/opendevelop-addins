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
            if (last.Contains("PowerShell 7 (pwsh)", StringComparison.Ordinal)) break;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Contains("PowerShell 7 (pwsh)", last);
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
        Assert.DoesNotContain("PowerShell 7 (pwsh)", list);

        // The alias after "gci" (line 6, column 4) completes to itself, described by its command.
        await WaitAsync("completion", async () => (await Ide.InvokeAsync("od.completions", path, 6, 4)).ToString(),
            r => r.Contains("Get-ChildItem", StringComparison.Ordinal));

        Assert.Contains("Write-Host", (await Ide.InvokeAsync("od.quick-info", path, 4, 7)).ToString());
        var definition = (await Ide.InvokeAsync("od.go-to-definition", path, 7, 3)).GetProperty("targets")[0];
        Assert.Equal(1, definition.GetProperty("line").GetInt32());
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
}
