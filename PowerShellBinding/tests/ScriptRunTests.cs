using OpenDevelop.Extensibility.Shell;
using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class ScriptRunTests
{
    [Fact]
    public void TheScriptRunsInItsFolder_KeyedByItsPath()
    {
        string script = Path.Combine(Path.GetTempPath(), "my scripts", "build.ps1");

        Assert.Equal(["-NoLogo", "-File", script], ScriptRun.Arguments(script));
        Assert.Equal(Path.GetDirectoryName(script), ScriptRun.WorkingDirectory(script));
        Assert.Equal("build.ps1", ScriptRun.Title(script));
        Assert.Equal("powershell:run:" + script, ScriptRun.SessionKey(script));
        Assert.NotEqual(ScriptRun.SessionKey(script), ScriptRun.SessionKey(Path.Combine(Path.GetTempPath(), "other.ps1")));
    }

    [Fact]
    public void Arguments_AreReadAsPowerShellReadsThem()
    {
        string script = Path.Combine(Path.GetTempPath(), "it's", "build.ps1");

        Assert.Equal(["-NoLogo", "-File", script], ScriptRun.Arguments(script, "  "));
        Assert.Equal(["-NoLogo", "-Command", "& '" + script.Replace("'", "''") + "' -Name 'a b' -Verbose; exit $LASTEXITCODE"],
            ScriptRun.Arguments(script, " -Name 'a b' -Verbose "));
    }

    [Fact]
    public void TheLaunchProfilesFolderAndVariables_ReachTheTerminal()
    {
        string script = Path.Combine(Path.GetTempPath(), "scripts", "build.ps1"), work = Path.Combine(Path.GetTempPath(), "work");
        var context = new FileRunContext(script, work, false) { Arguments = "-Fast", Environment = new Dictionary<string, string> { ["CI"] = "1" } };

        var request = ScriptRun.Request("/bin/pwsh", context, context.Arguments);

        Assert.Equal(("/bin/pwsh", work, "build.ps1", "powershell:run:" + script), (request.Executable, request.WorkingDirectory, request.Title, request.SessionKey));
        Assert.Equal(ScriptRun.Arguments(script, "-Fast"), request.Arguments);
        Assert.Equal("1", request.Environment!["CI"]);
    }
}
