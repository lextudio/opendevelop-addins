using System.Text.RegularExpressions;
using ICSharpCode.ContainerManager;
using Xunit;

public sealed class DockerfileLanguageTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-dockerfile-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    string Write(string path, string content = "")
    {
        // The locator builds paths with Path.Combine, so on Windows they use '\'; spell the fixture paths the same way.
        string full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    [Fact]
    public void NodeScript_RunsWithTheNodeBesideIt()
    {
        string other = Write("other/node"), node = Write("nvm/node"), script = Write("nvm/docker-langserver", "#!/usr/bin/env node\n");
        var launch = DockerfileServerLocator.Locate(null, [Path.GetDirectoryName(other)!, Path.GetDirectoryName(node)!], false);
        Assert.Equal(node, launch.Executable);
        Assert.Equal([script, "--stdio"], launch.Arguments);
    }

    [Fact]
    public void Windows_RunsThePackageScript()
    {
        string node = Write("nodejs/node.exe");
        Write("npm/docker-langserver.cmd", "@ECHO off\r\n");
        string script = Write("npm/node_modules/dockerfile-language-server-nodejs/bin/docker-langserver", "#!/usr/bin/env node\n");
        var launch = DockerfileServerLocator.Locate(null, [Path.Combine(root, "npm"), Path.Combine(root, "nodejs")], true);
        Assert.Equal(node, launch.Executable);
        Assert.Equal([script, "--stdio"], launch.Arguments);
    }

    [Fact]
    public void OtherShims_StartAsTheyAre()
    {
        string shim = Write("volta/docker-langserver", "#!/bin/sh\n");
        Assert.Equal(shim, DockerfileServerLocator.Locate(null, [Path.Combine(root, "volta")], false).Executable);
        Assert.Equal(shim, DockerfileServerLocator.Locate(shim, [], false).Executable);
    }

    [Fact]
    public void Missing_SaysWhatAndLinksToTheManual()
    {
        var nothing = DockerfileServerLocator.Locate(null, [root], false);
        Assert.Equal((null, false), (nothing.Executable, nothing.NodeMissing));
        Assert.Null(DockerfileServerLocator.Locate(Path.Combine(root, "gone"), [root], false).Executable);
        Write("bin/docker-langserver", "#!/usr/bin/env node\n");
        var noNode = DockerfileServerLocator.Locate(null, [Path.Combine(root, "bin")], false);
        Assert.Equal((null, true), (noNode.Executable, noNode.NodeMissing));

        Assert.Equal("https://opendevelop.net/manual/dockerfile", DockerfileLanguage.HelpUrl);
        Assert.Contains("dockerfile-language-server-nodejs", DockerfileLanguage.MissingServerMessage(nothing));
        Assert.Contains("Node.js", DockerfileLanguage.MissingServerMessage(noNode));
    }

    [Theory]
    [InlineData("/p/Dockerfile", true)]
    [InlineData(@"C:\p\dockerfile.dev", true)]
    [InlineData("/p/web.Dockerfile", true)]
    [InlineData("/p/Containerfile", true)]
    [InlineData("/p/MyDockerfile", false)]
    [InlineData("/Dockerfile/readme.md", false)]
    public void PathPattern_MatchesTheDeclaredFiles(string path, bool expected)
        => Assert.Equal(expected, Regex.IsMatch(path, DockerfileLanguage.PathPattern, RegexOptions.IgnoreCase));
}
