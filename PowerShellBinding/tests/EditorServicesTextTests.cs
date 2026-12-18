using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class EditorServicesTextTests
{
    [Theory]
    [InlineData("Get-ChildItem -Path .", 4, "Get-ChildItem")]
    [InlineData("Get-ChildItem -Path .", 0, "Get-ChildItem")]
    [InlineData("Get-ChildItem -Path .", 13, "Get-ChildItem")]
    [InlineData("x | Microsoft.PowerShell.Utility\\Write-Output", 30, "Microsoft.PowerShell.Utility\\Write-Output")]
    [InlineData("help about_Splatting", 8, "about_Splatting")]
    [InlineData("$a = 1", 3, "")]
    public void TheCommandAtTheCaret_IsAskedFor(string text, int caret, string expected)
        => Assert.Equal(expected, EditorServicesText.CommandName(text, caret, 0, caret));

    [Fact]
    public void ASelection_IsAskedForAsIs_ButNotAcrossLines()
    {
        Assert.Equal("Get-Item", EditorServicesText.CommandName("x Get-Item y", 1, 10, 1));
        Assert.Equal("", EditorServicesText.CommandName("a\nb", 0, 3, 0));
    }

    [Fact]
    public void TheAnswers_AreRead()
    {
        Assert.Equal("NAME\n    Get-Item", EditorServicesText.HelpText("{\"helpText\":\"NAME\\n    Get-Item\"}"));
        Assert.Null(EditorServicesText.HelpText("{\"helpText\":\"  \"}"));
        Assert.Null(EditorServicesText.HelpText("null"));
        Assert.Null(EditorServicesText.HelpText(null));
        Assert.Equal("Get-ChildItem | ForEach-Object { 1 }", EditorServicesText.ExpandedText("{\"text\":\"Get-ChildItem | ForEach-Object { 1 }\"}"));
    }
}
