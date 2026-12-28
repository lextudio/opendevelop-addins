using System.Text.Json;
using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class WalkthroughTests
{
    /// <summary>A text that a language lacks is shown as its key.</summary>
    [Fact]
    public void EveryTextIsInEveryLanguage()
    {
        var walkthrough = PowerShellWalkthrough.WriteScripts;
        string[] keys = [.. new[] { walkthrough.Title, walkthrough.Description }
            .Concat(walkthrough.Steps.SelectMany(step => new[] { step.Title, step.Text, step.Action?.DisplayName }))
            .OfType<string>().Where(text => text.StartsWith('%')).Select(text => text.Trim('%')).Order()];
        string[] files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, ".vsextension"), "string-resources.json", SearchOption.AllDirectories);

        Assert.Equal(22, files.Length);
        foreach (string file in files)
            Assert.Equal(keys, JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!.Keys.Order());
    }
}
