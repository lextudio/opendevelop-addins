using System.Text.Json.Nodes;
using OpenDevelop.PythonBinding;
using Xunit;

public sealed class PythonProjectTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-pyproj-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    string Write(string path)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "");
        return full;
    }

    static Dictionary<string, string?> Props(params (string Name, string? Value)[] values) => values.ToDictionary(v => v.Name, v => v.Value);

    [Fact]
    public void Run_ResolvesEveryPathAgainstTheProjectFolder()
    {
        string project = Write("app/app.pyproj");
        string main = Write("app/src/main.py");
        Directory.CreateDirectory(Path.Combine(root, "app/data"));
        var run = PythonProjectRun.From(project, Props(("StartupFile", "src/main.py"), ("WorkingDirectory", "data"),
            ("CommandLineArguments", "--name Ada"), ("InterpreterPath", ".venv/bin/python"), ("SearchPath", "src; lib")), out string? error);
        Assert.Null(error);
        Assert.NotNull(run);
        Assert.Equal(main, run.StartupFile);
        Assert.Equal(Path.Combine(root, "app", "data"), run.WorkingDirectory);
        Assert.Equal(Path.Combine(root, "app", ".venv", "bin", "python"), run.Interpreter);
        Assert.Equal("--name Ada", run.Arguments);
        Assert.Equal(Path.Combine(root, "app", "src") + Path.PathSeparator + Path.Combine(root, "app", "lib"), run.Environment["PYTHONPATH"]);
    }

    [Fact]
    public void Run_DefaultsToTheProjectFolderAndNoInterpreter()
    {
        string project = Write("app/app.pyproj");
        Write("app/main.py");
        var run = PythonProjectRun.From(project, Props(("StartupFile", "main.py"), ("WorkingDirectory", null), ("InterpreterPath", " ")), out _);
        Assert.NotNull(run);
        Assert.Equal(Path.Combine(root, "app"), run.WorkingDirectory);
        Assert.Null(run.Interpreter);
        Assert.Empty(run.Environment);
    }

    [Fact]
    public void Run_RefusesAMissingStartupFileOrFolder()
    {
        string project = Write("app/app.pyproj");
        Write("app/main.py");
        Assert.Null(PythonProjectRun.From(project, Props(), out string? none));
        Assert.Contains("StartupFile", none);
        Assert.Null(PythonProjectRun.From(project, Props(("StartupFile", "gone.py")), out string? missing));
        Assert.Contains("gone.py", missing);
        Assert.Null(PythonProjectRun.From(project, Props(("StartupFile", "main.py"), ("WorkingDirectory", "nowhere")), out string? folder));
        Assert.Contains("nowhere", folder);
    }

    [Fact]
    public void Launch_UsesTheProjectsFolderAndSearchPath()
    {
        var environment = new Dictionary<string, string> { ["PYTHONPATH"] = "/w/src" };
        var launch = DebugPythonFileCommand.CreateLaunch("/py", "/w/src/main.py", null, "/w", environment);
        var configuration = JsonNode.Parse(launch.Configuration)!;
        Assert.Equal("/w", (string?)configuration["cwd"]);
        Assert.Equal("/w", launch.WorkingDirectory);
        Assert.Equal("/w/src", (string?)configuration["env"]!["PYTHONPATH"]);
        var request = RunPythonFileCommand.CreateRequest("/py", "/w/src/main.py", null, "/w", environment);
        Assert.Equal("/w", request.WorkingDirectory);
        Assert.Equal("/w/src", request.Environment!["PYTHONPATH"]);
        Assert.Null(RunPythonFileCommand.CreateRequest("/py", "/w/src/main.py").Environment);
    }

    [Fact]
    public void Language_IsAPlainMSBuildLanguageWithItsTemplates()
    {
        Assert.Null(PythonProject.Language.Binding);
        Assert.Equal(".pyproj", PythonProject.Language.ProjectFileExtension);
        string template = Path.Combine(Path.GetDirectoryName(typeof(PythonProject).Assembly.Location)!, PythonProject.ProjectTemplates.Folder, "PythonApplication");
        Assert.True(File.Exists(Path.Combine(template, ".template.config", "template.json")), template);
        Assert.Contains("Sdk=\"OpenDevelop.Python.Sdk\"", File.ReadAllText(Path.Combine(template, "PythonApplication.pyproj")));
    }

    [Fact]
    public void Sdk_ShipsBesideTheManifest()
    {
        string sdk = Path.Combine(Path.GetDirectoryName(typeof(PythonProject).Assembly.Location)!, "Sdks", PythonProject.SdkName, "Sdk");
        Assert.True(File.Exists(Path.Combine(sdk, "Sdk.props")), sdk);
        Assert.True(File.Exists(Path.Combine(sdk, "Sdk.targets")), sdk);
        Assert.True(File.Exists(Path.Combine(sdk, "Rules", "PythonProject.xaml")), sdk);
    }
}
