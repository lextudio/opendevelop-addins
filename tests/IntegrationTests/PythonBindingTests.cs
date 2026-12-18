using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Python Binding without ty: a Python file opens with its highlighting, and the Error List says how to install ty.
/// OD_PYTHON_LSP_BIN names a missing file, which the add-in takes as the only candidate, so a ty on this machine is not used.
/// </summary>
public sealed class PythonBindingTests() : AddInTestBase("PythonBinding", "PythonBinding.addin")
{
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-Python-").FullName;

    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_PYTHON_LSP_BIN"] = Path.Combine(directory, "missing", "ty"),
    });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    [Fact]
    public async Task WithoutTy_TheErrorListSaysHowToInstallIt()
    {
        string path = Path.Combine(directory, "app.py");
        await File.WriteAllTextAsync(path, "print('hello')\n", TestContext.Current.CancellationToken);
        await OpenAsync(path);
        string last = "";
        for (int i = 0; i < 100; i++) {
            last = (await Ide.InvokeAsync("od.error-list")).ToString();
            if (last.Contains("uv tool install ty", StringComparison.Ordinal)) break;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Contains("uv tool install ty", last);
        Assert.Contains("docs.astral.sh/ty", last);
        Assert.DoesNotContain("at OpenDevelop.PythonBinding.", Ide.Output);
    }
}

/// <summary>
/// The real ty in the installed IDE. Opt-in: OD_TY_TEST_BIN names an installed ty, such as the one
/// <c>uv tool install ty</c> puts in ~/.local/bin. It is found on the PATH, not through OD_PYTHON_LSP_BIN.
/// </summary>
public sealed class PythonServerTests() : AddInTestBase("PythonBinding", "PythonBinding.addin")
{
    const string Source = """
        import os


        def greet(name: str) -> str:
            return "Hello, " + name


        count: int = greet("world")
        os.pa

        """;

    static string? Server => Environment.GetEnvironmentVariable("OD_TY_TEST_BIN");
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-PythonServer-").FullName;

    public override async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(File.Exists(Server), "OD_TY_TEST_BIN names no ty.");
        await base.InitializeAsync();
    }

    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_PYTHON_LSP_BIN"] = null,
        ["PATH"] = Path.GetDirectoryName(Server) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
    });

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null) await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    async Task<string> WaitAsync(string what, Func<Task<string>> read, Func<string, bool> done)
    {
        string last = "";
        for (int i = 0; i < 150; i++) {
            last = await read();
            if (done(last)) return last;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"{what}: {last}\n{Ide.Output}");
        return last;
    }

    [Fact]
    public async Task TypeErrors_Completion_HoverAndDefinition_WorkWithTy()
    {
        string path = Path.Combine(directory, "app.py");
        await File.WriteAllTextAsync(path, Source.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        await OpenAsync(path);

        // ty reports assigning the str result to an int.
        await WaitAsync("type error", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
            r => r.Contains("invalid-assignment", StringComparison.Ordinal) || r.Contains("not assignable", StringComparison.Ordinal));
        Assert.DoesNotContain("uv tool install ty", (await Ide.InvokeAsync("od.error-list")).ToString());

        // Members of the os module after "os.pa" (line 9, column 6).
        await WaitAsync("completion", async () => (await Ide.InvokeAsync("od.completions", path, 9, 6)).ToString(),
            r => r.Contains("\"path\"", StringComparison.Ordinal));

        Assert.Contains("str", (await Ide.InvokeAsync("od.quick-info", path, 8, 15)).ToString());
        var definition = (await Ide.InvokeAsync("od.go-to-definition", path, 8, 15)).GetProperty("targets")[0];
        Assert.Equal(4, definition.GetProperty("line").GetInt32());
    }
}

/// <summary>
/// Ruff beside ty in the installed IDE: its lint findings join ty's in the Error List, and Format Document uses its
/// formatter. Opt-in: OD_RUFF_TEST_BIN names an installed ruff (<c>uv tool install ruff</c>); ty need not be installed,
/// because OD_PYTHON_LSP_BIN names a missing ty and Ruff then serves the files alone.
/// </summary>
public sealed class PythonRuffTests() : AddInTestBase("PythonBinding", "PythonBinding.addin")
{
    static string? Ruff => Environment.GetEnvironmentVariable("OD_RUFF_TEST_BIN");
    static string? Ty => Environment.GetEnvironmentVariable("OD_TY_TEST_BIN");
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-PythonRuff-").FullName;

    public override async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(File.Exists(Ruff), "OD_RUFF_TEST_BIN names no ruff.");
        await base.InitializeAsync();
    }

    // With OD_TY_TEST_BIN as well, ty is the main server and Ruff its companion; without, Ruff serves alone.
    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_PYTHON_RUFF_BIN"] = Ruff,
        ["OD_PYTHON_LSP_BIN"] = File.Exists(Ty) ? Ty : Path.Combine(directory, "missing", "ty"),
    });

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null) await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    [Fact]
    public async Task RuffLints_AndFormatsTheDocument()
    {
        string path = Path.Combine(directory, "app.py");
        await File.WriteAllTextAsync(path, "import sys\nx = {'a':1}\n", TestContext.Current.CancellationToken);
        await OpenAsync(path);
        string last = "";
        for (int i = 0; i < 150 && !last.Contains("F401", StringComparison.Ordinal); i++) {
            last = (await Ide.InvokeAsync("od.error-list")).ToString();
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Contains("F401", last);
        var formatted = await Ide.InvokeAsync("od.format", path);
        Assert.True(formatted.GetProperty("count").GetInt32() > 0, formatted + "\n" + Ide.Output);
        string edits = string.Concat(formatted.GetProperty("edits").EnumerateArray().Select(e => e.GetProperty("newText").GetString()));
        Assert.Contains("{\"a\": 1}", edits);
    }
}

/// <summary>
/// Debug Python File: debugpy, started through Shell().StartDebugAdapterAsync, stops at a breakpoint, shows the call stack
/// and locals, steps and runs to the end. Opt-in: OD_DEBUGPY_TEST_PYTHON names a Python with debugpy installed (for
/// example a uv venv's bin/python after <c>uv pip install debugpy</c>).
/// </summary>
public sealed class PythonDebugTests() : AddInTestBase("PythonBinding", "PythonBinding.addin")
{
    const string Source = """
        def add(a, b):
            total = a + b
            return total

        name = input("name? ")
        result = add(2, 3)
        print("result", result, name)
        """;

    static string? Python => Environment.GetEnvironmentVariable("OD_DEBUGPY_TEST_PYTHON");
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-PythonDebug-").FullName;

    public override async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(File.Exists(Python), "OD_DEBUGPY_TEST_PYTHON names no Python.");
        await base.InitializeAsync();
    }

    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_PYTHON_BIN"] = Python,
        ["OD_PYTHON_LSP_BIN"] = Path.Combine(directory, "missing", "ty"),
        ["OD_PYTHON_RUFF_BIN"] = Path.Combine(directory, "missing", "ruff"),
    });

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null) {
            try { await Ide.InvokeAsync("od.debug.external-command", "stop"); } catch (Exception) { }
            await base.DisposeAsync();
        }
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    async Task<System.Text.Json.JsonElement> PausedAsync()
    {
        var state = await Ide.InvokeAsync("od.debug.external", 30);
        Assert.True(state.GetProperty("paused").GetBoolean(), state + "\n" + Ide.Output);
        return state;
    }

    /// <summary>Run Python File starts the file in the integrated terminal with the interpreter the debugger uses.</summary>
    [Fact]
    public async Task RunPythonFile_RunsItInTheTerminal()
    {
        string path = Path.Combine(directory, "run.py");
        string marker = Path.Combine(directory, "ran.txt");
        const string Run = """
            import os, sys
            with open(os.path.join(os.path.dirname(__file__), "ran.txt"), "w") as f:
                f.write(sys.executable)
            """;
        await File.WriteAllTextAsync(path, Run.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        await OpenAsync(path);
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "OpenDevelop.PythonBinding.RunPythonFileCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "Run Python File did not run: " + ran);
        for (int i = 0; i < 150 && !File.Exists(marker); i++)
            await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(marker), "run.py did not run.\n" + Ide.Output);
        // The terminal ran the interpreter Options (here OD_PYTHON_BIN) names, not another python on the PATH.
        Assert.Equal(Path.GetFullPath(Python!), Path.GetFullPath(await File.ReadAllTextAsync(marker, TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task BreakpointStepAndLocals_WorkWithDebugpy()
    {
        string path = Path.Combine(directory, "app.py");
        await File.WriteAllTextAsync(path, Source.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        await OpenAsync(path);
        var breakpoint = await Ide.InvokeAsync("od.debug.set-breakpoint", path, 2);
        Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());

        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "OpenDevelop.PythonBinding.DebugPythonFileCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "Debug Python File did not run: " + ran);

        // The program runs in a tab of the integrated terminal (debugpy's runInTerminal), where it reads its input. The
        // screen text drops the prompt's trailing space.
        string prompt = "";
        for (int i = 0; i < 150 && !prompt.Contains("name?", StringComparison.Ordinal); i++) {
            prompt = (await Ide.InvokeAsync("od.terminal.text")).ToString();
            if (!prompt.Contains("name?", StringComparison.Ordinal)) await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.True(prompt.Contains("name?", StringComparison.Ordinal), prompt + "\n" + (await Ide.InvokeAsync("od.terminal.list")) + "\n" + Ide.Output);
        Assert.True((await Ide.InvokeAsync("od.terminal.send", "Ada\r")).GetProperty("success").GetBoolean());

        var state = await PausedAsync();
        var top = state.GetProperty("frames")[0];
        Assert.Equal("add", top.GetProperty("name").GetString());
        Assert.Equal(2, top.GetProperty("line").GetInt32());
        Assert.Equal(path, top.GetProperty("file").GetString());
        string locals = state.GetProperty("locals").ToString();
        Assert.Contains("\"a\"", locals);
        Assert.Contains("\"b\"", locals);

        Assert.True((await Ide.InvokeAsync("od.debug.external-command", "stepover")).GetProperty("success").GetBoolean());
        string after = "";
        for (int i = 0; i < 100; i++) {
            state = await PausedAsync();
            after = state.ToString();
            if (state.GetProperty("frames")[0].GetProperty("line").GetInt32() == 3) break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Equal(3, state.GetProperty("frames")[0].GetProperty("line").GetInt32());
        Assert.Contains("total", after);

        Assert.True((await Ide.InvokeAsync("od.debug.external-command", "continue")).GetProperty("success").GetBoolean());
        bool ended = false;
        for (int i = 0; i < 150 && !ended; i++) {
            ended = !(await Ide.InvokeAsync("od.debug.external")).GetProperty("active").GetBoolean();
            if (!ended) await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.True(ended, "The Python session did not end.\n" + Ide.Output);
        string text = "";
        for (int i = 0; i < 50 && !text.Contains("result 5 Ada", StringComparison.Ordinal); i++) {
            text = (await Ide.InvokeAsync("od.terminal.text")).ToString();
            if (!text.Contains("result 5 Ada", StringComparison.Ordinal)) await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Contains("result 5 Ada", text);
        Assert.DoesNotContain("at OpenDevelop.PythonBinding.", Ide.Output);
    }
}
