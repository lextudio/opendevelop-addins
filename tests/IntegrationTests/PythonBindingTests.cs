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
