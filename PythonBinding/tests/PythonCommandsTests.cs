using System.Text.Json.Nodes;
using OpenDevelop.PythonBinding;
using Xunit;

public sealed class PythonCommandsTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("  a  b ", new[] { "a", "b" })]
    [InlineData("--name \"Ada Lovelace\" -v", new[] { "--name", "Ada Lovelace", "-v" })]
    [InlineData("'it''s' x", new[] { "its", "x" })]
    [InlineData("a\\ b \"q\\\"uote\"", new[] { "a b", "q\"uote" })]
    [InlineData("\"\"", new[] { "" })]
    public void CommandLine_SplitsLikeAShell(string line, string[] expected) => Assert.Equal(expected, CommandLine.Split(line));

    [Theory]
    [InlineData("localhost:5678", "localhost", 5678)]
    [InlineData("5678", "localhost", 5678)]
    [InlineData(" 10.0.0.2:9000 ", "10.0.0.2", 9000)]
    [InlineData("[::1]:5678", "::1", 5678)]
    public void Address_IsHostAndPort(string text, string host, int port)
    {
        Assert.True(AttachToDebugpyCommand.TryParseAddress(text, out string h, out int p));
        Assert.Equal(host, h);
        Assert.Equal(port, p);
    }

    [Theory]
    [InlineData("")]
    [InlineData(":5678")]
    [InlineData("host:")]
    [InlineData("host:70000")]
    [InlineData("host:-1")]
    [InlineData("host:port")]
    public void BadAddress_IsRefused(string text) => Assert.False(AttachToDebugpyCommand.TryParseAddress(text, out _, out _));

    [Fact]
    public void Attach_ConnectsToTheListeningDebugpy()
    {
        var launch = AttachToDebugpyCommand.CreateAttach("/env/bin/python", "localhost", 5678, new PythonSettings("", "", false));
        Assert.Equal("attach", launch.Request);
        Assert.Equal(["-m", "debugpy.adapter"], launch.Arguments);
        var configuration = JsonNode.Parse(launch.Configuration)!.AsObject();
        Assert.Equal("localhost", (string?)configuration["connect"]!["host"]);
        Assert.Equal(5678, (int)configuration["connect"]!["port"]!);
        Assert.False((bool)configuration["justMyCode"]!);
    }

    [Fact]
    public void Launch_PassesTheArgumentsAndJustMyCode()
    {
        var launch = DebugPythonFileCommand.CreateLaunch("/env/bin/python", "/w/app.py", new PythonSettings("", "--n 2 \"a b\"", false));
        var configuration = JsonNode.Parse(launch.Configuration)!.AsObject();
        Assert.Equal(["--n", "2", "a b"], configuration["args"]!.AsArray().Select(a => (string?)a).ToArray());
        Assert.False((bool)configuration["justMyCode"]!);
    }

    [Fact]
    public void Launch_InTheOutputPad_RedirectsTheOutput()
    {
        var launch = DebugPythonFileCommand.CreateLaunch("/env/bin/python", "/w/app.py", PythonSettings.Defaults with { Console = PythonSettings.OutputConsole });
        var configuration = JsonNode.Parse(launch.Configuration)!.AsObject();
        Assert.Equal("internalConsole", (string?)configuration["console"]);
        Assert.True((bool)configuration["redirectOutput"]!);
    }

    [Fact]
    public void Run_StartsPythonUnbufferedInTheFilesFolder()
    {
        var request = RunPythonFileCommand.CreateRequest("/env/bin/python", "/w/app.py", new PythonSettings("", "x 'y z'", true));
        Assert.Equal("/env/bin/python", request.Executable);
        Assert.Equal(["-u", "/w/app.py", "x", "y z"], request.Arguments);
        Assert.Equal("/w", request.WorkingDirectory);
        Assert.Equal("PythonBinding.Run:/w/app.py", request.SessionKey);
    }

    [Fact]
    public void Settings_AreInThePythonCategory()
    {
        foreach (var setting in new OpenDevelop.Extensibility.Settings.Setting[] { PythonSettings.InterpreterSetting, PythonSettings.ArgumentsSetting, PythonSettings.JustMyCodeSetting, PythonSettings.ConsoleSetting }) {
            Assert.Equal("pythonBinding", setting.ParentCategory!.Id);
            Assert.False(string.IsNullOrEmpty(setting.Description));
        }
        Assert.True(PythonSettings.Defaults.JustMyCode);
    }
}
