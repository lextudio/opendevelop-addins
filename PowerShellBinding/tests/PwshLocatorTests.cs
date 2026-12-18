using System.Text.RegularExpressions;
using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class PwshLocatorTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-pwsh-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    string Write(string path)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "");
        return full;
    }

    string Folder(string name) => Path.Combine(root, name);

    [Fact]
    public void FirstFolderWithPwsh_Wins()
    {
        string brew = Write("brew/pwsh");
        Write("usr/pwsh");
        Assert.Equal(brew, PwshLocator.Locate(null, [Folder("empty"), Folder("brew"), Folder("usr")], false, null));
    }

    [Fact]
    public void Windows_LooksForTheExe()
    {
        Write("a/pwsh");
        string exe = Write("b/pwsh.exe");
        Assert.Equal(exe, PwshLocator.Locate(null, [Folder("a"), Folder("b")], true, null));
        Assert.Null(PwshLocator.Locate(null, [Folder("b")], false, null));
    }

    [Fact]
    public void WindowsPowerShell_IsTheLastResort_OnWindowsOnly()
    {
        string desktop = Write("System32/WindowsPowerShell/v1.0/powershell.exe");
        string core = Write("ps7/pwsh.exe");
        Assert.Equal(core, PwshLocator.Locate(null, [Folder("ps7")], true, desktop));
        Assert.Equal(desktop, PwshLocator.Locate(null, [Folder("none")], true, desktop));
        Assert.Null(PwshLocator.Locate(null, [Folder("none")], false, desktop));
    }

    [Fact]
    public void Override_IsTheOnlyCandidate()
    {
        string onPath = Write("path/pwsh");
        string chosen = Write("chosen/pwsh");
        Assert.Equal(chosen, PwshLocator.Locate(chosen, [Folder("path")], false, null));
        // A wrong override is reported as missing rather than replaced by another PowerShell.
        Assert.Null(PwshLocator.Locate(Path.Combine(root, "missing", "pwsh"), [Path.GetDirectoryName(onPath)!], false, null));
    }

    [Fact]
    public void NoPowerShell_IsNull() => Assert.Null(PwshLocator.Locate(null, [Folder("none")], false, null));

    [Theory]
    [InlineData("/w/build.ps1", true)]
    [InlineData(@"C:\w\Module.PSM1", true)]
    [InlineData("/w/Module.psd1", true)]
    [InlineData("/w/types.ps1xml", false)]
    [InlineData("/w/notes.ps", false)]
    public void PathPattern_MatchesScriptsModulesAndDataFiles(string path, bool matches)
        => Assert.Equal(matches, Regex.IsMatch(path, PowerShellLanguage.PathPattern, RegexOptions.IgnoreCase));

    [Fact]
    public void MissingServer_PointsAtTheInstallPage()
    {
        Assert.StartsWith("https://learn.microsoft.com/powershell/", PowerShellLanguage.HelpUrl, StringComparison.Ordinal);
        Assert.Contains("pwsh", PowerShellLanguage.MissingServerMessage, StringComparison.Ordinal);
    }
}
