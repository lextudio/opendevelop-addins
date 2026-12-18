using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class PesterRunTests
{
    const string Tests = "BeforeAll { . $PSScriptRoot/Calc.ps1 }\n"          // 1
        + "Describe 'Add' {\n"                                              // 2
        + "    Context \"small numbers\" {\n"                               // 3
        + "        It 'adds' {\n"                                           // 4
        + "            Add 1 2 | Should -Be 3\n"                            // 5
        + "        }\n"                                                     // 6
        + "    }\n"                                                         // 7
        + "    It 'adds zero' { Add 1 0 | Should -Be 1 }\n"                 // 8
        + "}\n";                                                            // 9

    static int Offset(int line, int column) => Tests.Split('\n').Take(line - 1).Sum(l => l.Length + 1) + column;

    [Theory]
    [InlineData(5, 14, 4, "It adds")]
    [InlineData(4, 8, 4, "It adds")]
    [InlineData(7, 2, 3, "Context small numbers")]
    [InlineData(8, 20, 8, "It adds zero")]
    [InlineData(2, 0, 2, "Describe Add")]
    public void TheInnermostBlock_AtTheCaret_IsRun(int caretLine, int caretColumn, int line, string name)
        => Assert.Equal((line, name), PesterRun.BlockAt(Tests, Offset(caretLine, caretColumn)));

    [Fact]
    public void OutsideEveryBlock_TheWholeFileRuns()
    {
        Assert.Null(PesterRun.BlockAt(Tests, Offset(1, 3)));
        Assert.Null(PesterRun.BlockAt(Tests, Tests.Length));
    }

    [Fact]
    public void TheRunner_FiltersByLine_AndChecksForPester()
    {
        string file = "/t/it's/Calc.Tests.ps1";
        string one = PesterRun.Runner(file, 4);
        Assert.Contains("$configuration.Run.Path = '/t/it''s/Calc.Tests.ps1'", one);
        Assert.Contains("$configuration.Filter.Line = '/t/it''s/Calc.Tests.ps1:4'", one);
        Assert.Contains("Install-Module Pester", one);
        Assert.Contains("$configuration.Run.Exit = $true", one);
        Assert.DoesNotContain("Filter.Line", PesterRun.Runner(file, null));
    }
}
