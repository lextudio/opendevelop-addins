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
        Assert.Equal(brew, PwshLocator.Locate(null, [Folder("empty"), Folder("brew"), Folder("usr")], false));
    }

    [Fact]
    public void Windows_LooksForTheExe()
    {
        Write("a/pwsh");
        string exe = Write("b/pwsh.exe");
        Assert.Equal(exe, PwshLocator.Locate(null, [Folder("a"), Folder("b")], true));
        Assert.Null(PwshLocator.Locate(null, [Folder("b")], false));
    }

    [Fact]
    public void Override_IsTheOnlyCandidate()
    {
        string onPath = Write("path/pwsh");
        string chosen = Write("chosen/pwsh");
        Assert.Equal(chosen, PwshLocator.Locate(chosen, [Folder("path")], false));
        // A wrong override is reported as missing rather than replaced by another PowerShell.
        Assert.Null(PwshLocator.Locate(Path.Combine(root, "missing", "pwsh"), [Path.GetDirectoryName(onPath)!], false));
    }

    [Fact]
    public void NoPowerShell_IsNull() => Assert.Null(PwshLocator.Locate(null, [Folder("none")], false));

    [Theory]
    [InlineData("/w/build.ps1", true)]
    [InlineData(@"C:\w\Module.PSM1", true)]
    [InlineData("/w/Module.psd1", true)]
    [InlineData("/w/types.ps1xml", false)]
    [InlineData("/w/notes.ps", false)]
    public void PathPattern_MatchesScriptsModulesAndDataFiles(string path, bool matches)
        => Assert.Equal(matches, Regex.IsMatch(path, PowerShellLanguage.PathPattern, RegexOptions.IgnoreCase));

    [Theory]
    [InlineData("7.6.0", "7.6.0")]
    [InlineData("7.4.6\n", "7.4.6")]
    [InlineData("7.7.0-preview.2", "7.7.0")]
    [InlineData("", null)]
    [InlineData("pwsh: not found", null)]
    public void Version_IsReadFromWhatPwshPrints(string printed, string? expected)
        => Assert.Equal(expected, PwshVersion.Parse(printed)?.ToString());

    [Fact]
    public void OlderThan746_CannotRunTheServer()
    {
        Assert.Null(PwshVersion.Problem("/p/pwsh", new Version(7, 4, 6)));
        Assert.Null(PwshVersion.Problem("/p/pwsh", new Version(7, 6, 0)));
        // A version that could not be read is let through; the server says what is wrong.
        Assert.Null(PwshVersion.Problem("/p/pwsh", null));
        string? problem = PwshVersion.Problem("/p/pwsh", new Version(7, 4, 5));
        Assert.Contains("7.4.6 or later", problem);
        Assert.Contains("/p/pwsh is PowerShell 7.4.5", problem);
        Assert.NotNull(PwshVersion.Problem("/p/pwsh", new Version(7, 2, 0)));
    }

    [Fact]
    public void TheServer_IsToldVsCodesFormattingDefaults()
    {
        using var settings = System.Text.Json.JsonDocument.Parse(PowerShellSettings.Defaults.ServerSettingsJson());
        var formatting = settings.RootElement.GetProperty("powershell").GetProperty("codeFormatting");
        // Unset, each of these is false and Format Document moves braces onto lines of their own.
        Assert.True(formatting.GetProperty("openBraceOnSameLine").GetBoolean());
        Assert.True(formatting.GetProperty("whitespaceAroundOperator").GetBoolean());
        Assert.True(formatting.GetProperty("ignoreOneLineBlock").GetBoolean());
        Assert.True(settings.RootElement.GetProperty("powershell").GetProperty("scriptAnalysis").GetProperty("enable").GetBoolean());
    }

    [Fact]
    public void TheOptions_AreWhatTheServerIsTold()
    {
        var chosen = PowerShellSettings.Defaults with {
            FormattingPreset = "Allman", OpenBraceOnSameLine = false, PipelineIndentation = "IncreaseIndentationAfterEveryPipeline",
            AlignPropertyValuePairs = false, UseCorrectCasing = true, AutoCorrectAliases = true,
            ScriptAnalysis = false, ScriptAnalysisSettingsPath = "/rules/PSSA.psd1",
        };
        using var settings = System.Text.Json.JsonDocument.Parse(chosen.ServerSettingsJson());
        var powershell = settings.RootElement.GetProperty("powershell");
        var formatting = powershell.GetProperty("codeFormatting");
        Assert.Equal("Allman", formatting.GetProperty("preset").GetString());
        Assert.False(formatting.GetProperty("openBraceOnSameLine").GetBoolean());
        Assert.Equal("IncreaseIndentationAfterEveryPipeline", formatting.GetProperty("pipelineIndentationStyle").GetString());
        Assert.False(formatting.GetProperty("alignPropertyValuePairs").GetBoolean());
        Assert.True(formatting.GetProperty("useCorrectCasing").GetBoolean());
        Assert.True(formatting.GetProperty("autoCorrectAliases").GetBoolean());
        Assert.False(powershell.GetProperty("scriptAnalysis").GetProperty("enable").GetBoolean());
        Assert.Equal("/rules/PSSA.psd1", powershell.GetProperty("scriptAnalysis").GetProperty("settingsPath").GetString());
    }

    [Fact]
    public void AChosenPwsh_IsTheOnlyCandidate()
    {
        string missing = Path.Combine(Path.GetTempPath(), "no-such-folder", "pwsh");
        Assert.Null(PwshLocator.Locate(missing));
    }

    [Fact]
    public void MissingServer_PointsAtTheInstallPage()
    {
        Assert.StartsWith("https://learn.microsoft.com/powershell/", PowerShellLanguage.HelpUrl, StringComparison.Ordinal);
        Assert.Contains("pwsh", PowerShellLanguage.MissingServerMessage, StringComparison.Ordinal);
        Assert.Contains("7.4.6 or later", PowerShellLanguage.MissingServerMessage, StringComparison.Ordinal);
    }
}
