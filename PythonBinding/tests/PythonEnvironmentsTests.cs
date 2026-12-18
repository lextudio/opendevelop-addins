using System.Collections.Generic;
using OpenDevelop.PythonBinding;
using Xunit;

/// <summary>Interpreter discovery, what the project records for a choice, and how an environment is created.</summary>
public sealed class PythonEnvironmentsTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-pyenv-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Touch(params string[] parts)
    {
        string path = Path.Combine([root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    string Venv(string folder, string version)
    {
        string python = Touch(folder, "bin", "python");
        File.WriteAllText(Path.Combine(root, folder, "pyvenv.cfg"), "home = /usr/bin\nversion_info = " + version + ".final.0\n");
        return python;
    }

    PythonEnvironments.Sources Sources(params string[] pathFolders) => new(Path.Combine(root, "home"), pathFolders.Select(f => Path.Combine(root, f)).ToArray(), false);

    [Fact]
    public void Discover_FindsEverySourceNearestFirstWithoutDuplicates()
    {
        string local = Venv(Path.Combine("work", "app", ".venv"), "3.12.4");
        string parent = Venv(Path.Combine("work", "venv"), "3.11.9");
        string active = Venv("active", "3.10.1");
        string conda = Touch("home", "miniconda3", "envs", "data", "bin", "python");
        Touch("home", "miniconda3", "envs", "data", "conda-meta", "python-3.13.1-h123_0.json");
        string pyenvOld = Touch("home", ".pyenv", "versions", "3.9.18", "bin", "python");
        string pyenvNew = Touch("home", ".pyenv", "versions", "3.12.1", "bin", "python");
        string uv = Touch("home", ".local", "share", "uv", "python", "cpython-3.13.0-macos-aarch64-none", "bin", "python3");
        string system = Touch("usr", "bin", "python3");

        var found = PythonEnvironments.Discover(Path.Combine(root, "work", "app"),
            Sources("usr/bin", "usr/bin") with { VirtualEnv = Path.Combine(root, "active") });

        Assert.Equal([local, parent, active, conda, pyenvNew, pyenvOld, uv, system], found.Select(e => e.Python));
        Assert.Equal(["3.12.4", "3.11.9", "3.10.1", "3.13.1", "3.12.1", "3.9.18", "3.13.0", null], found.Select(e => e.Version));
        Assert.Equal(PythonEnvironmentKind.Local, found[0].Kind);
        Assert.Equal(PythonEnvironmentKind.Active, found[2].Kind);
        Assert.Equal(PythonEnvironmentKind.Conda, found[3].Kind);
        Assert.Equal(PythonEnvironmentKind.Uv, found[6].Kind);
        Assert.Equal(PythonEnvironmentKind.System, found[7].Kind);
        Assert.True(found[0].IsVirtual);
        Assert.False(found[4].IsVirtual);
        Assert.Equal(".venv (3.12.4) – virtual environment", found[0].DisplayName);
    }

    [Fact]
    public void Discover_ReadsCondaEnvironmentsRecordedAnywhere()
    {
        string elsewhere = Touch("projects", "ml-env", "bin", "python");
        Directory.CreateDirectory(Path.Combine(root, "home", ".conda"));
        File.WriteAllText(Path.Combine(root, "home", ".conda", "environments.txt"), Path.Combine(root, "projects", "ml-env") + "\n\nrelative/ignored\n");

        var found = PythonEnvironments.Discover(null, Sources());

        Assert.Equal(PythonEnvironmentKind.Conda, Assert.Single(found, e => e.Python == elsewhere).Kind);
    }

    [Fact]
    public void ValueFor_LeavesTheProjectsOwnEnvironmentToDiscoveryAndKeepsOthersPortable()
    {
        string project = Touch("app", "App.pyproj");
        string own = Touch("app", ".venv", "bin", "python");
        string second = Touch("app", "tools", "venv", "bin", "python");
        string outside = Touch("other", "bin", "python");

        Assert.Null(PythonProjectInterpreter.ValueFor(project, own, false));
        Assert.Equal(Path.Combine("tools", "venv", "bin", "python"), PythonProjectInterpreter.ValueFor(project, second, false));
        Assert.Equal(outside, PythonProjectInterpreter.ValueFor(project, outside, false));
        Assert.Equal(second, PythonProjectInterpreter.Resolve(project, Path.Combine("tools", "venv", "bin", "python")));
        Assert.Null(PythonProjectInterpreter.Resolve(project, " "));
    }

    [Fact]
    public void EnvironmentPlan_PrefersUvAndInstallsRequirementsWhenPresent()
    {
        string folder = Path.Combine(root, "app");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, ".venv");
        string python = Path.Combine(target, "bin", "python");

        var bare = PythonEnvironments.Discover(null, Sources());
        Assert.Empty(bare);
        var withoutRequirements = EnvironmentPlan.For(folder, target, "/usr/bin/python3", null, false);
        Assert.Equal(["-m", "venv", target], Assert.Single(withoutRequirements).Arguments);

        File.WriteAllText(Path.Combine(folder, "requirements.txt"), "rich\n");
        var uv = EnvironmentPlan.For(folder, target, "/usr/bin/python3", "/bin/uv", false);
        Assert.Equal(["venv", "--python", "/usr/bin/python3", target], uv[0].Arguments);
        Assert.Equal(["pip", "install", "--python", python, "-r", Path.Combine(folder, "requirements.txt")], uv[1].Arguments);
        var pip = EnvironmentPlan.For(folder, target, "/usr/bin/python3", null, false);
        Assert.Equal(python, pip[1].Executable);
        Assert.Equal(["venv", target], EnvironmentPlan.For(folder, target, null, "/bin/uv", false)[0].Arguments);
        Assert.Throws<ArgumentException>(() => EnvironmentPlan.For(folder, target, null, null, false));
    }
}

/// <summary>What ty is told about the interpreter.</summary>
public sealed class PythonTyEnvironmentTests
{
    static OpenDevelop.Extensibility.Workspaces.ProjectSnapshot Project(string path) => new(Path.GetFileNameWithoutExtension(path), path, "", "", []);

    [Fact]
    public void SettingsFor_NamesTheInterpreterOrNothing()
    {
        Assert.Equal("{}", PythonTyEnvironment.SettingsFor(null));
        Assert.Equal("""{"ty":{"configuration":{"environment":{"python":"/e/bin/python"}}}}""", PythonTyEnvironment.SettingsFor("/e/bin/python"));
    }

    [Fact]
    public void SettingsFor_GivesEachProjectFolderItsOwnInterpreter()
    {
        var folders = new Dictionary<string, string?> { ["/s/A"] = "/a/bin/python", ["/s/B"] = null };
        Assert.Equal("""{"ty":{"configuration":{"environment":{"python":"/a/bin/python"}}},"$folders":{"/s/A":{"ty":{"configuration":{"environment":{"python":"/a/bin/python"}}}},"/s/B":{}}}""",
            PythonTyEnvironment.SettingsFor("/a/bin/python", folders));
        Assert.Equal("{}", PythonTyEnvironment.SettingsFor(null, new Dictionary<string, string?>()));
    }

    [Fact]
    public void ProjectFor_IsTheInnermostPythonProjectHoldingTheFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "od-pair");
        string outer = Path.Combine(root, "Outer.pyproj"), inner = Path.Combine(root, "Inner", "Inner.pyproj"), lib = Path.Combine(root, "Inner", "Lib.csproj");
        string[] projects = [outer, inner, lib];
        Assert.Equal(inner, PythonTyEnvironment.ProjectFor(Path.Combine(root, "Inner", "main.py"), projects));
        Assert.Equal(outer, PythonTyEnvironment.ProjectFor(Path.Combine(root, "InnerX", "main.py"), projects));
        Assert.Null(PythonTyEnvironment.ProjectFor(Path.Combine(Path.GetTempPath(), "elsewhere.py"), projects));
        Assert.Null(PythonTyEnvironment.ProjectFor(null, projects));
    }

    [Fact]
    public void ChooseProject_PrefersTheStartupPythonProject()
    {
        var solution = new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot("/s/S.sln", [Project("/s/Lib.csproj"), Project("/s/A.pyproj"), Project("/s/B.pyproj")]);
        Assert.Equal("/s/A.pyproj", PythonTyEnvironment.ChooseProject(solution));
        Assert.Equal("/s/B.pyproj", PythonTyEnvironment.ChooseProject(new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot(solution.Path, solution.Projects) { StartupProjects = ["/s/Lib.csproj", "/s/B.pyproj"] }));
        Assert.Null(PythonTyEnvironment.ChooseProject(new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot("/s/S.sln", [Project("/s/Lib.csproj")])));
        Assert.Null(PythonTyEnvironment.ChooseProject(null));

    }

    [Fact]
    public void StatusFor_NamesTheEnvironmentAndRunsThePicker()
    {
        Assert.Null(PythonTyEnvironment.StatusFor(null, "/x/envs/work/bin/python"));
        var item = PythonTyEnvironment.StatusFor("/p/App.pyproj", "/x/envs/work/bin/python");
        Assert.NotNull(item);
        Assert.Equal(PythonTyEnvironment.StatusBarItemId, item.Id);
        Assert.Equal("work", item.Text);
        Assert.Equal(PythonTyEnvironment.PythonLogo, item.Icon);
        Assert.Contains("/x/envs/work/bin/python", item.Tooltip);
        Assert.Equal(typeof(PythonInterpreterStatusCommand), item.Command);
        Assert.Equal("python3.12", PythonTyEnvironment.StatusFor("/p/App.pyproj", "/usr/local/python3.12")!.Text);
    }

    [Fact]
    public void StatusFor_AddsTheVersionTheEnvironmentGives()
    {
        string environment = Path.Combine(Path.GetTempPath(), "od-status-" + Guid.NewGuid().ToString("N"), "work");
        Directory.CreateDirectory(Path.Combine(environment, "bin"));
        try {
            File.WriteAllText(Path.Combine(environment, "pyvenv.cfg"), "home = /usr/bin\nversion_info = 3.13.1\n");
            Assert.Equal("work (3.13.1)", PythonTyEnvironment.StatusFor("/p/App.pyproj", Path.Combine(environment, "bin", "python"))!.Text);
        } finally {
            Directory.Delete(Path.GetDirectoryName(environment)!, recursive: true);
        }
    }
}
