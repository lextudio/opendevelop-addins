using System.Text.Json.Nodes;
using OpenDevelop.PythonBinding;
using Xunit;

public sealed class PythonDebuggingTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-py-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    string Write(string path)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "");
        return full;
    }

    [Fact]
    public void NearestVirtualEnvironment_Wins()
    {
        string outer = Write("w/.venv/bin/python");
        string inner = Write("w/pkg/venv/bin/python");
        Write("bin/python3");
        Assert.Equal(inner, PythonInterpreterLocator.Locate(Path.Combine(root, "w/pkg/app.py"), null, null, [Path.Combine(root, "bin")], false));
        Assert.Equal(outer, PythonInterpreterLocator.Locate(Path.Combine(root, "w/app.py"), null, null, [Path.Combine(root, "bin")], false));
    }

    [Fact]
    public void WithoutEnvironment_ActiveVirtualEnvThenPath()
    {
        string active = Write("env/bin/python");
        string onPath = Write("bin/python3");
        Assert.Equal(active, PythonInterpreterLocator.Locate(Path.Combine(root, "w/app.py"), null, Path.Combine(root, "env"), [Path.Combine(root, "bin")], false));
        Assert.Equal(onPath, PythonInterpreterLocator.Locate(Path.Combine(root, "w/app.py"), null, null, [Path.Combine(root, "bin")], false));
        Assert.Null(PythonInterpreterLocator.Locate(Path.Combine(root, "w/app.py"), null, null, [Path.Combine(root, "none")], false));
    }

    [Fact]
    public void Windows_UsesScriptsFolder()
    {
        string python = Write("w/.venv/Scripts/python.exe");
        Write("w/.venv/bin/python");
        Assert.Equal(python, PythonInterpreterLocator.Locate(Path.Combine(root, "w/app.py"), null, null, [], true));
    }

    [Fact]
    public void Override_IsTheOnlyCandidate()
    {
        Write("w/.venv/bin/python");
        string chosen = Write("x/python");
        Assert.Equal(chosen, PythonInterpreterLocator.Locate(Path.Combine(root, "w/app.py"), chosen, null, [], false));
        Assert.Null(PythonInterpreterLocator.Locate(Path.Combine(root, "w/app.py"), Path.Combine(root, "missing"), null, [], false));
    }

    [Fact]
    public void Launch_RunsDebugpyAdapterOnTheFile()
    {
        string file = Path.Combine(root, "w", "app.py");
        var launch = DebugPythonFileCommand.CreateLaunch("/env/bin/python", file);
        Assert.Equal("/env/bin/python", launch.Executable);
        Assert.Equal(["-m", "debugpy.adapter"], launch.Arguments);
        Assert.Equal("launch", launch.Request);
        Assert.Equal("python", launch.AdapterId);
        Assert.Equal([".py"], launch.BreakpointExtensions);
        var configuration = JsonNode.Parse(launch.Configuration)!.AsObject();
        Assert.Equal(file, (string?)configuration["program"]);
        Assert.Equal(Path.GetDirectoryName(file), (string?)configuration["cwd"]);
        Assert.Equal("/env/bin/python", (string?)configuration["python"]![0]);
        Assert.Equal("integratedTerminal", (string?)configuration["console"]);
        Assert.False((bool)configuration["redirectOutput"]!);
    }

    [Fact]
    public void Ruff_IsFoundLikeTy()
    {
        string ruff = Write("uv/ruff");
        Assert.Equal(ruff, ToolLocator.Locate("ruff", null, [Path.Combine(root, "uv")], false));
    }
}
