using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class EditorServicesLaunchTests
{
    [Fact]
    public void Arguments_StartTheBundledServerOverStdio()
    {
        var arguments = EditorServicesLaunch.Arguments("/b", "/s", isWindows: false, "1.2.3");

        Assert.Equal(["-NoLogo", "-NoProfile", "-NonInteractive", "-Command"], arguments.Take(4));
        string command = arguments[4];
        Assert.Equal(5, arguments.Count);
        Assert.StartsWith("& '" + EditorServicesLaunch.StartScript("/b") + "'", command, StringComparison.Ordinal);
        Assert.Contains(" -HostName OpenDevelop -HostProfileId OpenDevelop -HostVersion 1.2.3", command, StringComparison.Ordinal);
        Assert.Contains(" -BundledModulesPath '/b'", command, StringComparison.Ordinal);
        Assert.Contains(" -LogPath '" + Path.Combine("/s", "EditorServices.log") + "'", command, StringComparison.Ordinal);
        Assert.Contains(" -SessionDetailsPath '" + Path.Combine("/s", "session.json") + "'", command, StringComparison.Ordinal);
        Assert.Contains(" -Stdio ", command, StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_BypassesTheExecutionPolicyForTheStartScript()
    {
        var arguments = EditorServicesLaunch.Arguments("/b", "/s", isWindows: true, "1.0.0");
        Assert.Equal(["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command"], arguments.Take(6));
    }

    [Fact]
    public void Quote_DoublesSingleQuotes_AndExpandsNothing()
    {
        Assert.Equal("'/Users/o''brien/$x'", EditorServicesLaunch.Quote("/Users/o'brien/$x"));
    }

    [Fact]
    public void TheBuildShipsTheServer_WithoutTheCompatibilityProfiles()
    {
        string bundle = EditorServicesLaunch.BundleFolder;
        Assert.True(File.Exists(EditorServicesLaunch.StartScript(bundle)), bundle);
        string analyzer = Assert.Single(Directory.GetDirectories(Path.Combine(bundle, "PSScriptAnalyzer")));
        Assert.True(File.Exists(Path.Combine(analyzer, "PSScriptAnalyzer.psd1")));
        Assert.False(Directory.Exists(Path.Combine(analyzer, "compatibility_profiles")));
        Assert.False(Directory.Exists(Path.Combine(bundle, "docs")));
    }
}
