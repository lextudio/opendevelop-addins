using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class SelectionRunTests
{
    const string Text = "$a = 1\r\nif ($a) {\r\n    'yes'\r\n}\r\nelse { 'no' }\r\n";

    [Fact]
    public void TheSelection_IsRun()
    {
        int start = Text.IndexOf("if", StringComparison.Ordinal);
        int end = Text.IndexOf("'no' }", StringComparison.Ordinal) + "'no' }".Length;
        Assert.Equal("if ($a) {\r\n    'yes'\r\n}\r\nelse { 'no' }", SelectionRun.CodeToRun(Text, start, end - start, end));
    }

    [Theory]
    [InlineData(0, "$a = 1")]
    [InlineData(3, "$a = 1")]
    [InlineData(6, "$a = 1")]
    [InlineData(8, "if ($a) {")]
    [InlineData(17, "if ($a) {")]
    public void WithoutASelection_TheCaretsLineIsRun(int caret, string expected)
    {
        Assert.Equal(expected, SelectionRun.CodeToRun(Text, caret, 0, caret));
    }

    [Fact]
    public void ABlankLine_RunsNothing()
    {
        Assert.Equal("", SelectionRun.CodeToRun("a\n\n  \nb", 3, 0, 3));
        Assert.Equal("", SelectionRun.CodeToRun("", 0, 0, 0));
        Assert.Equal("last", SelectionRun.CodeToRun("first\nlast", 10, 0, 10));
    }

    [Fact]
    public void OneLine_IsTypedAsItIs()
    {
        Assert.Equal("Get-Date -Format 'yyyy'", SelectionRun.CommandLine("Get-Date -Format 'yyyy'", () => throw new InvalidOperationException("no file for one line")));
    }

    [Fact]
    public void SeveralLines_AreDotSourcedFromAFile()
    {
        Assert.Equal(". '/s/o''brien/selection-1.ps1'", SelectionRun.CommandLine("if ($a) {\n 'yes'\n}", () => "/s/o'brien/selection-1.ps1"));
        Assert.Equal(". '/s/2.ps1'", SelectionRun.CommandLine("a\rb", () => "/s/2.ps1"));
    }

    [Fact]
    public void TheSession_StartsWithTheFirstLine_AndStays()
    {
        var request = SelectionRun.Request("/usr/bin/pwsh", "Get-Date", "/w", isWindows: false);
        Assert.Equal("/usr/bin/pwsh", request.Executable);
        Assert.Equal(["-NoLogo", "-NoExit", "-Command", "Get-Date"], request.Arguments);
        Assert.Equal("/w", request.WorkingDirectory);
        Assert.Equal(SelectionRun.SessionKey, request.SessionKey);
        Assert.Equal(["-NoLogo", "-NoExit", "-ExecutionPolicy", "Bypass", "-Command", "Get-Date"],
            SelectionRun.Request("pwsh.exe", "Get-Date", "C:\\w", isWindows: true).Arguments);
    }
}
