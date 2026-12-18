using System.Text.RegularExpressions;
using OpenDevelop.PythonBinding;
using Xunit;

public sealed class TyLocatorTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-ty-").FullName;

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
    public void FirstFolderWithTy_Wins()
    {
        string uv = Write("uv/ty");
        Write("cargo/ty");
        Assert.Equal(uv, TyLocator.Locate(null, [Folder("empty"), Folder("uv"), Folder("cargo")], false));
    }

    [Fact]
    public void Windows_LooksForTheExe()
    {
        Write("a/ty");
        string exe = Write("b/ty.exe");
        Assert.Equal(exe, TyLocator.Locate(null, [Folder("a"), Folder("b")], true));
        Assert.Null(TyLocator.Locate(null, [Folder("b")], false));
    }

    [Fact]
    public void Override_IsTheOnlyCandidate()
    {
        string onPath = Write("path/ty");
        string chosen = Write("chosen/ty");
        Assert.Equal(chosen, TyLocator.Locate(chosen, [Folder("path")], false));
        // A wrong override is reported as missing rather than replaced by another ty.
        Assert.Null(TyLocator.Locate(Path.Combine(root, "missing", "ty"), [Path.GetDirectoryName(onPath)!], false));
    }

    [Fact]
    public void NoTy_IsNull() => Assert.Null(TyLocator.Locate(null, [Folder("none")], false));

    [Theory]
    [InlineData("/w/app.py", true)]
    [InlineData(@"C:\w\stubs.PYI", true)]
    [InlineData("/w/app.pyc", false)]
    [InlineData("/w/python.txt", false)]
    public void PathPattern_MatchesSourcesAndStubs(string path, bool matches)
        => Assert.Equal(matches, Regex.IsMatch(path, PythonLanguage.PathPattern, RegexOptions.IgnoreCase));

    [Fact]
    public void MissingServer_PointsAtTheInstallPage()
    {
        Assert.StartsWith("https://docs.astral.sh/ty/", PythonLanguage.HelpUrl, StringComparison.Ordinal);
        Assert.Contains("uv tool install ty", PythonLanguage.MissingServerMessage, StringComparison.Ordinal);
    }
}
