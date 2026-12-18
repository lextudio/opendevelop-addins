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
}
