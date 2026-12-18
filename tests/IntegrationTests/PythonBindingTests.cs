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

    /// <summary>
    /// ty resolves imports from the interpreter the Python project names (InterpreterPath), which lies outside the project where
    /// ty would not look on its own, and follows the project when another interpreter is chosen.
    /// </summary>
    [Fact]
    public async Task Ty_UsesTheProjectsInterpreter()
    {
        string python = await StandInEnvironmentAsync("other", "onlyhere");
        string second = await StandInEnvironmentAsync("second", "onlyelse");
        string folder = Path.Combine(directory, "Uses");
        Directory.CreateDirectory(folder);
        string project = Path.Combine(folder, "Uses.pyproj");
        await File.WriteAllTextAsync(project, $"""
            <Project Sdk="OpenDevelop.Python.Sdk">
              <PropertyGroup>
                <StartupFile>main.py</StartupFile>
                <InterpreterPath>{python}</InterpreterPath>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        string main = Path.Combine(folder, "main.py");
        await File.WriteAllTextAsync(main, "from onlyhere import X\nfrom onlyelse import Y\n\nprint(X, Y)\n", TestContext.Current.CancellationToken);
        var opened = await Ide.InvokeAsync("od.open-solution", project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
        await OpenAsync(main);

        // The unresolvable import shows that ty has checked the file; the other one resolves only through the project's interpreter.
        string errors = await WaitAsync("unresolved import", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
            r => r.Contains(Unresolved("onlyelse"), StringComparison.Ordinal) && !r.Contains(Unresolved("onlyhere"), StringComparison.Ordinal));
        Assert.DoesNotContain(Unresolved("onlyhere"), errors);

        // The status bar names the interpreter; clicking it chooses another, which restarts ty, which then resolves the other import.
        await WaitAsync("the interpreter in the status bar", async () => (await Ide.InvokeAsync("od.status-bar.extension-items")).ToString(),
            r => r.Contains("\"text\":\"other (3.12.4)\",\"icon\":\"Icons.16x16.PythonLogo\"", StringComparison.Ordinal) && r.Contains("\"visible\":true", StringComparison.Ordinal));
        var invoked = await Ide.InvokeAsync("od.status-bar.click-extension-item", "PythonBinding.Interpreter");
        Assert.True(invoked.GetProperty("started").GetBoolean(), invoked.ToString());
        await WaitAsync("the interpreter dialog", async () => (await Ide.InvokeAsync("od.extension-dialog.read", "MessageText")).ToString(),
            r => r.Contains("\"shown\":true", StringComparison.Ordinal));
        await Ide.InvokeAsync("od.extension-dialog.set-text", "PathBox", second);
        await Ide.InvokeAsync("od.extension-dialog.click", "OKButton");
        await WaitAsync("ty restarted with the other interpreter", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
            r => r.Contains(Unresolved("onlyhere"), StringComparison.Ordinal) && !r.Contains(Unresolved("onlyelse"), StringComparison.Ordinal));
        await WaitAsync("the new interpreter in the status bar", async () => (await Ide.InvokeAsync("od.status-bar.extension-items")).ToString(),
            r => r.Contains("\"text\":\"second (3.12.4)\",\"icon\":\"Icons.16x16.PythonLogo\"", StringComparison.Ordinal));
    }

    /// <summary>Two Python projects of one solution, each naming its own interpreter: ty checks each against its own.</summary>
    [Fact]
    public async Task Ty_ChecksEachProjectAgainstItsOwnInterpreter()
    {
        string root = Path.Combine(directory, "Pair");
        var mains = new List<string>();
        foreach (string name in new[] { "First", "Second" }) {
            string module = "only" + name.ToLowerInvariant();
            string python = await StandInEnvironmentAsync("env" + name, module);
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".pyproj"), $"""
                <Project Sdk="OpenDevelop.Python.Sdk">
                  <PropertyGroup>
                    <StartupFile>{module}.py</StartupFile>
                    <InterpreterPath>{python}</InterpreterPath>
                  </PropertyGroup>
                </Project>
                """, TestContext.Current.CancellationToken);
            string main = Path.Combine(folder, module + ".py");
            await File.WriteAllTextAsync(main, $"from {module} import X\nfrom nothere import Y\n\nprint(X, Y)\n", TestContext.Current.CancellationToken);
            mains.Add(main);
        }
        string solution = Path.Combine(root, "Pair.slnx");
        await File.WriteAllTextAsync(solution, """
            <Solution>
              <Project Path="First/First.pyproj" />
              <Project Path="Second/Second.pyproj" />
            </Solution>
            """, TestContext.Current.CancellationToken);
        var opened = await Ide.InvokeAsync("od.open-solution", solution);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
        foreach (string main in mains)
            await OpenAsync(main);

        // Both files are checked (each reports the import no environment has), and each resolves the module only its own
        // project's environment has: with one interpreter for the solution, one of them would not.
        string errors = await WaitAsync("both files checked", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
            r => r.Contains(Unresolved("nothere"), StringComparison.Ordinal)
                && r.Contains("onlyfirst.py", StringComparison.Ordinal) && r.Contains("onlysecond.py", StringComparison.Ordinal));
        Assert.DoesNotContain(Unresolved("onlyfirst"), errors);
        Assert.DoesNotContain(Unresolved("onlysecond"), errors);

        // The status bar names the interpreter of the file in front: Second's was opened last, then First's comes back.
        await WaitAsync("the second project's interpreter in the status bar", async () => (await Ide.InvokeAsync("od.status-bar.extension-items")).ToString(),
            r => r.Contains("\"text\":\"envSecond (3.12.4)\",\"icon\":\"Icons.16x16.PythonLogo\"", StringComparison.Ordinal));
        await OpenAsync(mains[0]);
        await WaitAsync("the first project's interpreter in the status bar", async () => (await Ide.InvokeAsync("od.status-bar.extension-items")).ToString(),
            r => r.Contains("\"text\":\"envFirst (3.12.4)\",\"icon\":\"Icons.16x16.PythonLogo\"", StringComparison.Ordinal));
    }

    /// <summary>A project that names no interpreter: ty follows the one Tools &gt; Options &gt; Python names.</summary>
    [Fact]
    public async Task Ty_FollowsTheOptionsInterpreter()
    {
        string python = await StandInEnvironmentAsync("options", "onlyhere");
        string folder = Path.Combine(directory, "Plain");
        Directory.CreateDirectory(folder);
        string project = Path.Combine(folder, "Plain.pyproj");
        await File.WriteAllTextAsync(project, """
            <Project Sdk="OpenDevelop.Python.Sdk">
              <PropertyGroup>
                <StartupFile>main.py</StartupFile>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        string main = Path.Combine(folder, "main.py");
        await File.WriteAllTextAsync(main, "from onlyhere import X\n\nprint(X)\n", TestContext.Current.CancellationToken);
        var opened = await Ide.InvokeAsync("od.open-solution", project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
        await OpenAsync(main);
        await WaitAsync("unresolved import", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
            r => r.Contains(Unresolved("onlyhere"), StringComparison.Ordinal));

        var saved = await Ide.InvokeAsync("od.options.extension-page-save", "OpenDevelop.PythonBinding.Settings", "PythonBinding.Interpreter", python);
        Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
        try {
            await WaitAsync("ty restarted with the Options interpreter", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
                r => !r.Contains(Unresolved("onlyhere"), StringComparison.Ordinal));
        } finally {
            await Ide.InvokeAsync("od.options.extension-page-save", "OpenDevelop.PythonBinding.Settings", "PythonBinding.Interpreter", "");
        }
    }

    /// <summary>
    /// A folder with a pyproject.toml opens as a folder workspace (the Python language's folder marker), and ty checks its
    /// files against the folder's own .venv.
    /// </summary>
    [Fact]
    public async Task PyprojectFolder_OpensAsAFolderWorkspace()
    {
        string folder = Path.Combine(directory, "pyfolder");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "pyproject.toml"), "[project]\nname = \"pyfolder\"\nversion = \"0.1.0\"\n", TestContext.Current.CancellationToken);
        await StandInEnvironmentAtAsync(Path.Combine(folder, ".venv"), "onlyhere");
        string main = Path.Combine(folder, "main.py");
        await File.WriteAllTextAsync(main, "from onlyhere import X\nfrom onlyelse import Y\n\nprint(X, Y)\n", TestContext.Current.CancellationToken);

        var queued = await Ide.InvokeAsync("od.test.queue-dialog-answer", "folder", System.Text.Json.JsonSerializer.Serialize(new[] { folder }));
        Assert.True(queued.GetProperty("success").GetBoolean(), queued.ToString());
        var opened = await Ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace");
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
        try {
            await WaitAsync("the folder in the Projects pad", async () => (await Ide.InvokeAsync("od.project-browser.node", "WorkspaceFile", "main.py")).ToString(),
                r => r.Contains("\"found\":true", StringComparison.Ordinal));
            await OpenAsync(main);
            await WaitAsync("ty with the folder's .venv", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
                r => r.Contains(Unresolved("onlyelse"), StringComparison.Ordinal) && !r.Contains(Unresolved("onlyhere"), StringComparison.Ordinal));
        } finally {
            await Ide.InvokeAsync("od.main-menu.invoke-id", "Close", "FolderWorkspace");
        }
    }

    /// <summary>Any folder opens as a folder workspace, as in Visual Studio Code: here one with only a .py file and a .venv.</summary>
    [Fact]
    public async Task PlainFolder_OpensAsAFolderWorkspace()
    {
        string folder = Path.Combine(directory, "plain");
        Directory.CreateDirectory(folder);
        await StandInEnvironmentAtAsync(Path.Combine(folder, ".venv"), "onlyhere");
        string main = Path.Combine(folder, "main.py");
        await File.WriteAllTextAsync(main, "from onlyhere import X\nfrom onlyelse import Y\n\nprint(X, Y)\n", TestContext.Current.CancellationToken);

        var queued = await Ide.InvokeAsync("od.test.queue-dialog-answer", "folder", System.Text.Json.JsonSerializer.Serialize(new[] { folder }));
        Assert.True(queued.GetProperty("success").GetBoolean(), queued.ToString());
        var opened = await Ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace");
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
        try {
            await WaitAsync("the folder in the Projects pad", async () => (await Ide.InvokeAsync("od.project-browser.node", "WorkspaceFile", "main.py")).ToString(),
                r => r.Contains("\"found\":true", StringComparison.Ordinal));
            await OpenAsync(main);
            await WaitAsync("ty with the folder's .venv", async () => (await Ide.InvokeAsync("od.error-list")).ToString(),
                r => r.Contains(Unresolved("onlyelse"), StringComparison.Ordinal) && !r.Contains(Unresolved("onlyhere"), StringComparison.Ordinal));
        } finally {
            await Ide.InvokeAsync("od.main-menu.invoke-id", "Close", "FolderWorkspace");
        }
    }

    // A stand-in virtual environment with one package: pyvenv.cfg and site-packages are all ty reads.
    private Task<string> StandInEnvironmentAsync(string name, string module) => StandInEnvironmentAtAsync(Path.Combine(directory, "envs", name), module);

    private static async Task<string> StandInEnvironmentAtAsync(string environment, string module)
    {
        string package = Path.Combine(environment, "lib", "python3.12", "site-packages", module);
        Directory.CreateDirectory(package);
        Directory.CreateDirectory(Path.Combine(environment, "bin"));
        string interpreter = Path.Combine(environment, "bin", "python");
        await File.WriteAllTextAsync(interpreter, "", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(environment, "pyvenv.cfg"), "home = /usr/bin\nversion_info = 3.12.4\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(package, "__init__.py"), "X = 1\nY = 2\n", TestContext.Current.CancellationToken);
        return interpreter;
    }

    // ty's message, as the Error List's JSON spells its backticks.
    private static string Unresolved(string module) => "resolve imported module \\u0060" + module;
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

/// <summary>
/// Python projects: the IDE resolves OpenDevelop.Python.Sdk from the add-in, loads a .pyproj without a binding class of the
/// add-in's own, creates one from the New Project dialog, and Ctrl+F5 runs its startup file through the add-in's launcher.
/// </summary>
public sealed class PythonProjectJourneyTests() : AddInTestBase("PythonBinding", "PythonBinding.addin")
{
    static string? Python => Environment.GetEnvironmentVariable("OD_DEBUGPY_TEST_PYTHON");
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-PythonProject-").FullName;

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
        await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    /// <summary>Ctrl+F5 builds the project with the add-in's SDK, then runs the startup file in its working directory with its search path.</summary>
    [Fact]
    public async Task StartWithoutDebugging_RunsTheStartupFile()
    {
        string folder = Path.Combine(directory, "App");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        Directory.CreateDirectory(Path.Combine(folder, "lib"));
        Directory.CreateDirectory(Path.Combine(folder, "data"));
        string project = Path.Combine(folder, "App.pyproj");
        await File.WriteAllTextAsync(project, """
            <Project Sdk="OpenDevelop.Python.Sdk">
              <PropertyGroup>
                <StartupFile>src/main.py</StartupFile>
                <WorkingDirectory>data</WorkingDirectory>
                <SearchPath>lib</SearchPath>
                <CommandLineArguments>--name Ada</CommandLineArguments>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "lib", "helper.py"), "def greet(name):\n    return 'hello ' + name\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "main.py"), """
            import os, sys
            import helper
            with open("ran.txt", "w") as f:
                f.write(helper.greet(sys.argv[2]) + "|" + os.getcwd() + "|" + sys.executable)
            """.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        var opened = await Ide.InvokeAsync("od.open-solution", project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
        var properties = (await Ide.InvokeAsync("od.project.properties", "App", "StartupFile;OutputType")).ToString();
        Assert.Contains("src/main.py", properties);

        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "RunWithoutDebugger");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "Start Without Debugging did not run: " + ran);
        string marker = Path.Combine(folder, "data", "ran.txt");
        for (int i = 0; i < 300 && !File.Exists(marker); i++)
            await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(marker), "main.py did not run.\n" + (await Ide.InvokeAsync("od.terminal.text")) + "\n" + Ide.Output);
        string[] parts = (await File.ReadAllTextAsync(marker, TestContext.Current.CancellationToken)).Split('|');
        Assert.Equal("hello Ada", parts[0]);
        Assert.Equal(Path.GetFullPath(Path.Combine(folder, "data")), Path.GetFullPath(parts[1]).Replace("/private/var/", "/var/"), ignoreCase: false);
        Assert.Equal(Path.GetFullPath(Python!), Path.GetFullPath(parts[2]));
    }

    /// <summary>Project Options shows the SDK's rule as a Python tab, which edits the project file.</summary>
    [Fact]
    public async Task ProjectOptions_EditsTheRuleProperties()
    {
        string folder = Path.Combine(directory, "Opts");
        Directory.CreateDirectory(folder);
        string project = Path.Combine(folder, "Opts.pyproj");
        await File.WriteAllTextAsync(project, """
            <Project Sdk="OpenDevelop.Python.Sdk">
              <PropertyGroup>
                <StartupFile>main.py</StartupFile>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "main.py"), "print(1)\n", TestContext.Current.CancellationToken);
        var opened = await Ide.InvokeAsync("od.open-solution", project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
        var options = await Ide.InvokeAsync("od.project-browser.open-project-options", "Opts");
        Assert.True(options.GetProperty("success").GetBoolean(), options + "\n" + Ide.Output);

        var read = await Ide.InvokeAsync("od.project-options.exercise-page", "Python", null!, "StartupFile");
        Assert.True(read.GetProperty("success").GetBoolean(), read.ToString());
        Assert.Equal("main.py", read.GetProperty("value").GetString());
        var written = await Ide.InvokeAsync("od.project-options.exercise-page", "Python", "app/run.py", "CommandLineArguments");
        Assert.True(written.GetProperty("success").GetBoolean(), written.ToString());
        string text = await File.ReadAllTextAsync(project, TestContext.Current.CancellationToken);
        Assert.Contains("<CommandLineArguments>app/run.py</CommandLineArguments>", text);
        Assert.Contains("<StartupFile>main.py</StartupFile>", text);
    }

    /// <summary>
    /// Project > Select Python Interpreter writes the chosen interpreter to the project; Project > Create Python Environment makes the
    /// project's .venv and, since the project then finds it on its own, removes InterpreterPath again.
    /// </summary>
    [Fact]
    public async Task SelectInterpreter_ThenCreateEnvironment()
    {
        string folder = Path.Combine(directory, "Envs");
        Directory.CreateDirectory(folder);
        string project = Path.Combine(folder, "Envs.pyproj");
        await File.WriteAllTextAsync(project, """
            <Project Sdk="OpenDevelop.Python.Sdk">
              <PropertyGroup>
                <StartupFile>main.py</StartupFile>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "main.py"), "print(1)\n", TestContext.Current.CancellationToken);
        var opened = await Ide.InvokeAsync("od.open-solution", project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);

        var invoked = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "OpenDevelop.PythonBinding.SelectPythonInterpreterCommand", "Envs");
        Assert.True(invoked.GetProperty("started").GetBoolean(), invoked.ToString());
        await WaitAsync(async () => (await Ide.InvokeAsync("od.extension-dialog.read", "MessageText")).GetProperty("shown").GetBoolean(), "the interpreter dialog");
        var typed = await Ide.InvokeAsync("od.extension-dialog.set-text", "PathBox", Python!);
        Assert.True(typed.GetProperty("success").GetBoolean(), typed.ToString());
        await Ide.InvokeAsync("od.extension-dialog.click", "OKButton");
        string expected = "<InterpreterPath>" + Python + "</InterpreterPath>";
        await WaitAsync(async () => (await File.ReadAllTextAsync(project)).Contains(expected), "InterpreterPath in the project");

        invoked = await Ide.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "OpenDevelop.PythonBinding.CreatePythonEnvironmentCommand", "Envs");
        Assert.True(invoked.GetProperty("started").GetBoolean(), invoked.ToString());
        string venvPython = OperatingSystem.IsWindows() ? Path.Combine(folder, ".venv", "Scripts", "python.exe") : Path.Combine(folder, ".venv", "bin", "python");
        await WaitAsync(async () => File.Exists(venvPython) && !(await File.ReadAllTextAsync(project)).Contains("<InterpreterPath>"),
            "the .venv and InterpreterPath removed", TimeSpan.FromMinutes(2));
    }

    async Task WaitAsync(Func<Task<bool>> condition, string what, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (!await condition()) {
            if (DateTime.UtcNow > deadline) {
                var dialogs = await Ide.InvokeAsync("od.test.suppressed-dialogs");
                Assert.Fail("Timed out waiting for " + what + ". Suppressed dialogs: " + dialogs + "\n" + Ide.Output);
            }
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>File > New > Project offers Python Application, which writes an SDK project the IDE loads.</summary>
    [Fact]
    public async Task NewProject_PythonApplication()
    {
        Assert.True((await Ide.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
        // The dialog reads the installed templates after it opens.
        string status = "";
        for (int i = 0; i < 120; i++) {
            var state = await Ide.InvokeAsync("od.new-template-dialog.status");
            status = state.ToString();
            if (state.GetProperty("open").GetBoolean() && state.GetProperty("templateCount").GetInt32() > 0)
                break;
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
        var submitted = await Ide.InvokeAsync("od.new-solution-dialog.create", "Python Application", "Hello", directory, "Hello");
        Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted + "\n" + Ide.Output);
        string project = Path.Combine(directory, "Hello", "Hello", "Hello.pyproj");
        for (int i = 0; i < 150 && !File.Exists(project); i++)
            await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(project), "No " + project + ":\n" + string.Join("\n", Directory.GetFiles(directory, "*", SearchOption.AllDirectories)) + "\n" + Ide.Output);
        string text = await File.ReadAllTextAsync(project, TestContext.Current.CancellationToken);
        Assert.Contains("Sdk=\"OpenDevelop.Python.Sdk\"", text);
        Assert.Contains("<StartupFile>main.py</StartupFile>", text);
        Assert.True(File.Exists(Path.Combine(directory, "Hello", "Hello", "main.py")));
        string properties = "";
        for (int i = 0; i < 50 && !properties.Contains("main.py", StringComparison.Ordinal); i++) {
            properties = (await Ide.InvokeAsync("od.project.properties", "Hello", "StartupFile")).ToString();
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Contains("main.py", properties);
    }
}

/// <summary>
/// pytest in the Unit Tests pad: the add-in's test provider discovers a Python project's tests, in folders, files and classes,
/// and the pad runs them with the project's interpreter and shows each result.
/// </summary>
public sealed class PythonPytestTests() : AddInTestBase("PythonBinding", "PythonBinding.addin")
{
    static string? Python => Environment.GetEnvironmentVariable("OD_PYTEST_TEST_PYTHON");
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-Pytest-").FullName;

    public override async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(File.Exists(Python), "OD_PYTEST_TEST_PYTHON names no Python with pytest.");
        await base.InitializeAsync();
    }

    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_PYTHON_LSP_BIN"] = Path.Combine(directory, "missing", "ty"),
        ["OD_PYTHON_RUFF_BIN"] = Path.Combine(directory, "missing", "ruff"),
        // A folder workspace names no interpreter: this one is the only Python the add-in may use.
        ["OD_PYTHON_BIN"] = Python,
    });

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null) try { await Ide.InvokeAsync("od.debug.external-command", "stop"); } catch (Exception) { }
        await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    /// <summary>A project with a class of two tests (one failing) and a skipped test, open, with its tests in the pad.</summary>
    async Task<string> OpenCalcAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        string folder = Path.Combine(directory, "Calc");
        Directory.CreateDirectory(Path.Combine(folder, "tests"));
        string project = Path.Combine(folder, "Calc.pyproj");
        // The interpreter that has pytest is the project's own; no other one does.
        await File.WriteAllTextAsync(project, $"""
            <Project Sdk="OpenDevelop.Python.Sdk">
              <PropertyGroup>
                <StartupFile>calc.py</StartupFile>
                <InterpreterPath>{Python}</InterpreterPath>
              </PropertyGroup>
            </Project>
            """, ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "calc.py"), "def add(a, b):\n    return a + b\n", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "tests", "test_calc.py"), """
            import pytest
            from calc import add

            class TestAdd:
                def test_adds(self):
                    assert add(2, 3) == 5

                def test_wrong(self):
                    assert add(2, 2) == 5

            @pytest.mark.skip(reason="later")
            def test_later():
                pass
            """.ReplaceLineEndings("\n"), ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "conftest.py"), "", ct); // puts the project folder on sys.path
        var opened = await Ide.InvokeAsync("od.open-solution", project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);

        string tree = "";
        for (int i = 0; i < 150 && !tree.Contains("test_wrong", StringComparison.Ordinal); i++) {
            await Ide.InvokeAsync("od.unit-test.refresh");
            tree = (await Ide.InvokeAsync("od.unit-test.tree")).ToString();
            if (!tree.Contains("test_wrong", StringComparison.Ordinal)) await Task.Delay(400, ct);
        }
        if (!tree.Contains("test_wrong", StringComparison.Ordinal))
            Assert.Fail("No pytest tests in the pad: " + tree + "\n" + Ide.Output);
        return tree;
    }

    [Fact]
    public async Task UnitTestsPad_DiscoversAndRunsPytestTests_WithTheProjectsInterpreter()
    {
        string tree = await OpenCalcAsync();
        // Folder and file are namespaces, the class a class, the tests methods.
        foreach (var (name, type) in new[] { ("tests", "namespace"), ("test_calc.py", "namespace"), ("TestAdd", "class"), ("test_adds", "method") })
            Assert.Contains($"\"displayName\":\"{name}\",\"result\":\"None\",\"type\":\"{type}\"", tree);

        var run = await Ide.InvokeAsync("od.unit-test.run", 120);
        Assert.True(run.GetProperty("completed").GetBoolean(), run + "\n" + Ide.Output);
        Assert.Equal((1, 1, 1), (run.GetProperty("passed").GetInt32(), run.GetProperty("failed").GetInt32(), run.GetProperty("skipped").GetInt32()));
        Assert.Contains("test_wrong", run.GetProperty("failedTests").ToString());
        // pytest's report reached the Unit Tests output.
        string output = (await Ide.InvokeAsync("od.unit-test.output")).ToString();
        Assert.Contains("1 failed, 1 passed, 1 skipped", output);
    }

    /// <summary>Debug on a test runs pytest under debugpy in the IDE's debugger: it stops at a breakpoint in the code under test, and the result reaches the pad.</summary>
    [Fact]
    public async Task UnitTestsPad_DebugsAPytestTest_StoppingAtABreakpoint()
    {
        var ct = TestContext.Current.CancellationToken;
        await OpenCalcAsync();
        string calc = Path.Combine(directory, "Calc", "calc.py");
        var breakpoint = await Ide.InvokeAsync("od.debug.set-breakpoint", calc, 2);
        Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());

        var debugging = Ide.InvokeAsync("od.unit-test.debug-one", "test_adds", 120);
        var state = await Ide.InvokeAsync("od.debug.external", 60);
        Assert.True(state.GetProperty("paused").GetBoolean(), state + "\n" + Ide.Output);
        var top = state.GetProperty("frames")[0];
        Assert.Equal(("add", 2), (top.GetProperty("name").GetString(), top.GetProperty("line").GetInt32()));
        Assert.Contains("\"a\"", state.GetProperty("locals").ToString());

        Assert.True((await Ide.InvokeAsync("od.debug.external-command", "continue")).GetProperty("success").GetBoolean());
        var done = await debugging;
        Assert.True(done.GetProperty("completed").GetBoolean(), done + "\n" + Ide.Output);
        string tree = (await Ide.InvokeAsync("od.unit-test.tree")).ToString();
        Assert.Contains("\"displayName\":\"test_adds\",\"result\":\"Success\"", tree);
    }

    /// <summary>A folder opened as a workspace with a pyproject.toml has its pytest tests in the pad, without a project.</summary>
    [Fact]
    public async Task UnitTestsPad_RunsThePytestTestsOfAFolderWorkspace()
    {
        var ct = TestContext.Current.CancellationToken;
        string folder = Path.Combine(directory, "Lib");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "pyproject.toml"), "[project]\nname = \"lib\"\nversion = \"0.1\"\n", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "test_lib.py"), "def test_one():\n    assert 1 == 1\n\ndef test_two():\n    assert 2 == 3\n", ct);
        var queued = await Ide.InvokeAsync("od.test.queue-dialog-answer", "folder", System.Text.Json.JsonSerializer.Serialize(new[] { folder }));
        Assert.True(queued.GetProperty("success").GetBoolean(), queued.ToString());
        var opened = await Ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace");
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);

        string tree = "";
        for (int i = 0; i < 150 && !tree.Contains("test_two", StringComparison.Ordinal); i++) {
            await Ide.InvokeAsync("od.unit-test.refresh");
            tree = (await Ide.InvokeAsync("od.unit-test.tree")).ToString();
            if (!tree.Contains("test_two", StringComparison.Ordinal)) await Task.Delay(400, ct);
        }
        if (!tree.Contains("test_two", StringComparison.Ordinal))
            Assert.Fail("No pytest tests for the folder: " + tree + "\n" + Ide.Output);
        // The folder is the root, as a project would be.
        Assert.Contains("\"displayName\":\"Lib\",\"result\":\"None\",\"type\":\"project\"", tree);

        var run = await Ide.InvokeAsync("od.unit-test.run", 120);
        Assert.True(run.GetProperty("completed").GetBoolean(), run + "\n" + Ide.Output);
        Assert.Equal((1, 1), (run.GetProperty("passed").GetInt32(), run.GetProperty("failed").GetInt32()));
        Assert.Contains("test_two", run.GetProperty("failedTests").ToString());
    }

    /// <summary>
    /// A folder with a pyproject.toml gets a .pyproj from Switch Views and opens as that project, with the tests and the
    /// startup file the folder had; the Folder View is one switch away again.
    /// </summary>
    [Fact]
    public async Task SwitchViews_CreatesAPyprojForAFolder_AndOpensItAsAProject()
    {
        var ct = TestContext.Current.CancellationToken;
        string folder = Path.Combine(directory, "Pkg");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "pyproject.toml"), "[project]\nname = \"pkg\"\nversion = \"0.1\"\n", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "main.py"), "print('pkg')\n", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "test_pkg.py"), "def test_pkg():\n    assert True\n", ct);
        var queued = await Ide.InvokeAsync("od.test.queue-dialog-answer", "folder", System.Text.Json.JsonSerializer.Serialize(new[] { folder }));
        Assert.True(queued.GetProperty("success").GetBoolean(), queued.ToString());
        var opened = await Ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace");
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);

        var toolbar = await Ide.InvokeAsync("od.project-browser.toolbar");
        Assert.True(toolbar.GetProperty("folderView").GetBoolean(), toolbar.ToString());
        Assert.Contains(toolbar.GetProperty("views").EnumerateArray(), v => v.GetProperty("label").GetString() == "Create Pkg.pyproj");
        var switched = await Ide.InvokeAsync("od.project-browser.switch-view", "Create Pkg.pyproj");
        Assert.True(switched.GetProperty("success").GetBoolean(), switched + "\n" + Ide.Output);
        Assert.False(switched.GetProperty("folderView").GetBoolean(), switched.ToString());
        string pyproj = Path.Combine(folder, "Pkg.pyproj");
        Assert.Equal("<Project Sdk=\"OpenDevelop.Python.Sdk\" />\n", await File.ReadAllTextAsync(pyproj, ct));

        // The SDK takes the folder's entry point (and its files: the tests below are found through the project).
        var properties = await Ide.InvokeAsync("od.project.properties", "Pkg", "StartupFile");
        Assert.True(properties.GetProperty("success").GetBoolean(), properties.ToString());
        Assert.Contains("main.py", properties.ToString());

        string tree = "";
        for (int i = 0; i < 150 && !tree.Contains("test_pkg", StringComparison.Ordinal); i++) {
            await Ide.InvokeAsync("od.unit-test.refresh");
            tree = (await Ide.InvokeAsync("od.unit-test.tree")).ToString();
            if (!tree.Contains("test_pkg", StringComparison.Ordinal)) await Task.Delay(400, ct);
        }
        Assert.Contains("test_pkg", tree);

        // Back to the folder: the project's solution is its view now, so no project file entry is offered twice.
        var back = await Ide.InvokeAsync("od.project-browser.switch-view", "Folder View");
        Assert.True(back.GetProperty("success").GetBoolean() && back.GetProperty("folderView").GetBoolean(), back + "\n" + Ide.Output);
        var labels = (await Ide.InvokeAsync("od.project-browser.toolbar")).GetProperty("views").EnumerateArray()
            .Select(v => v.GetProperty("label").GetString()).ToArray();
        Assert.Equal(["Folder View", "Pkg.sln"], labels);
    }

    /// <summary>
    /// Package restore is off by default: the first Python project with packages asks (suppressed in test mode, so the answer is no
    /// answer and nothing is installed). With the option on, opening the project installs its requirements into its environment.
    /// </summary>
    [Fact]
    public async Task PackageRestore_AsksFirst_ThenInstallsWhenTurnedOn()
    {
        var ct = TestContext.Current.CancellationToken;
        const string Page = "OpenDevelop.PythonBinding.Settings", Setting = "PythonBinding.RestorePackages";
        string folder = Path.Combine(directory, "Restore");
        Directory.CreateDirectory(folder);
        string project = Path.Combine(folder, "Restore.pyproj");
        await File.WriteAllTextAsync(project, $"""
            <Project Sdk="OpenDevelop.Python.Sdk">
              <PropertyGroup>
                <StartupFile>main.py</StartupFile>
                <InterpreterPath>{Python}</InterpreterPath>
              </PropertyGroup>
            </Project>
            """, ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "main.py"), "import pytest\n", ct);
        // Already in the test interpreter, so the install needs no network.
        await File.WriteAllTextAsync(Path.Combine(folder, "requirements.txt"), "pytest\n", ct);

        var page = (await Ide.InvokeAsync("od.options.extension-page", Page)).ToString();
        Assert.Contains("Restore packages when a project opens", page);
        await Ide.InvokeAsync("od.test.suppressed-dialogs", "true");
        var opened = await Ide.InvokeAsync("od.open-solution", project);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
        await WaitUntilAsync(async () => (await Ide.InvokeAsync("od.test.suppressed-dialogs")).ToString().Contains("lists packages in requirements.txt"), "the restore question");
        Assert.DoesNotContain("Restored the packages", (await Ide.InvokeAsync("od.output-text", "Python Packages")).GetProperty("text").GetString());

        var saved = await Ide.InvokeAsync("od.options.extension-page-save", Page, Setting, "on");
        Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
        try {
            opened = await Ide.InvokeAsync("od.open-solution", project);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
            string text = "";
            await WaitUntilAsync(async () => (text = (await Ide.InvokeAsync("od.output-text", "Python Packages")).GetProperty("text").GetString() ?? "")
                .Contains("Restored the packages of Restore.pyproj.") || text.Contains("failed"), "the restore", TimeSpan.FromMinutes(2));
            Assert.Contains("Restored the packages of Restore.pyproj.", text);
            Assert.Contains(Path.Combine(folder, "requirements.txt"), text);
        } finally {
            await Ide.InvokeAsync("od.options.extension-page-save", Page, Setting, "ask");
        }
    }

    /// <summary>A folder opened as a workspace restores like a project, into the environment its files run with.</summary>
    [Fact]
    public async Task PackageRestore_RestoresAFolderWorkspace()
    {
        var ct = TestContext.Current.CancellationToken;
        const string Page = "OpenDevelop.PythonBinding.Settings", Setting = "PythonBinding.RestorePackages";
        string folder = Path.Combine(directory, "Scripts");
        Directory.CreateDirectory(folder);
        // Tool settings only, so the packages come from requirements.txt (already in the test interpreter: no network).
        await File.WriteAllTextAsync(Path.Combine(folder, "pyproject.toml"), "[tool.pytest.ini_options]\naddopts = \"-q\"\n", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "requirements.txt"), "pytest\n", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "main.py"), "import pytest\n", ct);

        var saved = await Ide.InvokeAsync("od.options.extension-page-save", Page, Setting, "on");
        Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
        try {
            var queued = await Ide.InvokeAsync("od.test.queue-dialog-answer", "folder", System.Text.Json.JsonSerializer.Serialize(new[] { folder }));
            Assert.True(queued.GetProperty("success").GetBoolean(), queued.ToString());
            var opened = await Ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace");
            Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + Ide.Output);
            string text = "";
            await WaitUntilAsync(async () => (text = (await Ide.InvokeAsync("od.output-text", "Python Packages")).GetProperty("text").GetString() ?? "")
                .Contains("Restored the packages of Scripts.") || text.Contains("failed"), "the folder's restore", TimeSpan.FromMinutes(2));
            Assert.Contains("Restored the packages of Scripts.", text);
            Assert.Contains(Path.Combine(folder, "requirements.txt"), text);
        } finally {
            await Ide.InvokeAsync("od.options.extension-page-save", Page, Setting, "ask");
        }
    }

    async Task WaitUntilAsync(Func<Task<bool>> condition, string what, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (!await condition()) {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Timed out waiting for " + what + ". Suppressed dialogs: " + await Ide.InvokeAsync("od.test.suppressed-dialogs") + "\n" + Ide.Output);
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
    }
}
