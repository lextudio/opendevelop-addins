using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>One IDE per test class with the class's package loaded; subclasses add their journeys.</summary>
public abstract class AddInTestBase(string package, string manifest) : IAsyncLifetime
{
    protected AddInIde Ide { get; private set; } = null!;
    protected string Package { get; } = package;

    public async ValueTask InitializeAsync() => Ide = await AddInIde.StartAsync(Package);
    public async ValueTask DisposeAsync() => await Ide.DisposeAsync();

    /// <summary>The add-in's manifest was read, accepted by the host and not disabled.</summary>
    [Fact]
    public async Task AddIn_IsLoaded()
    {
        var entry = await Ide.FindAddInAsync(manifest);
        Assert.True(entry is not null, $"{manifest} is not among the loaded add-ins:\n{await Ide.InvokeAsync("od.addins")}\n{Ide.Output}");
        Assert.True(entry.Value.GetProperty("enabled").GetBoolean(), entry.Value.ToString());
        Assert.DoesNotContain("Cannot find class", Ide.Output);
    }

    /// <summary>Opens a file and returns what od.active-view then reports.</summary>
    protected async Task<JsonElement> OpenAsync(string path)
    {
        var opened = await Ide.InvokeAsync("od.open-file", path);
        Assert.True(opened.TryGetProperty("opened", out var ok) && ok.GetBoolean(), "od.open-file failed: " + opened);
        return await Ide.InvokeAsync("od.active-view");
    }
}
