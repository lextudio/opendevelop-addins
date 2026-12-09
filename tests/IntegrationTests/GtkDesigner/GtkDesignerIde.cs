using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// One installed OpenDevelop with the GtkDesigner package loaded, shared by every GTK designer journey (the
/// "GTK designer" collection). It offers the few helpers the journeys used from OpenDevelop's own app fixture:
/// solution reopening, native pointer and key input, and polling.
/// </summary>
public sealed class GtkDesignerIde : IAsyncLifetime
{
    AddInIde ide = null!;

    public async ValueTask InitializeAsync() => ide = await AddInIde.StartAsync("GtkDesigner");
    public async ValueTask DisposeAsync() => await ide.DisposeAsync();

    /// <summary>The repository root (the folder holding addins.txt): fixtures, NuGet.config and outputs are found from it.</summary>
    public static string RepositoryRoot
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "addins.txt"))) return d.FullName;
            throw new DirectoryNotFoundException("Could not locate the repository root (addins.txt) from " + AppContext.BaseDirectory);
        }
    }

    public string Output => ide.Output;

    public Task<JsonElement> InvokeAsync(string action, params object[] args) => ide.InvokeAsync(action, args);

    public Task<JsonElement> ReopenSolutionAsync(string path) => ide.InvokeAsync("od.open-solution", path);

    /// <summary>Whether od.activate put the window in front: its verified "foregrounded" on Windows and macOS (where
    /// injected input goes only to the frontmost application), "nativeFocused" on Linux, where it cannot verify that.</summary>
    static bool IsForegrounded(JsonElement activation)
    {
        if (activation.TryGetProperty("foregrounded", out var foreground) && foreground.ValueKind == JsonValueKind.True)
            return true;
        return OperatingSystem.IsLinux()
            && activation.TryGetProperty("nativeFocused", out var native)
            && native.ValueKind == JsonValueKind.True;
    }

    async Task EnsureForegroundAsync()
    {
        JsonElement activation = default;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            activation = await InvokeAsync("od.activate");
            if (IsForegrounded(activation)) return;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("OpenDevelop could not be brought to the OS foreground before native input: " + activation);
    }

    Task<JsonElement> PointAsync(string action, double x, double y, string? button) =>
        ide.PostUiActionAsync(action, button == null ? new { x, y } : new { x, y, button });

    public async Task<JsonElement> PressPointerAsync(double x, double y, bool ensureForeground = true, string? button = null)
    {
        if (ensureForeground) await EnsureForegroundAsync();
        return await PointAsync("press", x, y, button);
    }

    public Task<JsonElement> MovePointerAsync(double x, double y) => PointAsync("move", x, y, null);
    public Task<JsonElement> DragMovePointerAsync(double x, double y) => PointAsync("drag-move", x, y, null);
    public Task<JsonElement> ReleasePointerAsync(double x, double y, string? button = null) => PointAsync("release", x, y, button);

    public async Task<JsonElement> KeyDownAsync(string key, bool ensureForeground = true)
    {
        if (ensureForeground) await EnsureForegroundAsync();
        return await ide.PostUiActionAsync("keydown", new { key });
    }

    public Task<JsonElement> KeyUpAsync(string key) => ide.PostUiActionAsync("keyup", new { key });

    public static async Task<bool> PollUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, int initialDelayMs = 50, int maxDelayMs = 1000)
    {
        var deadline = DateTime.UtcNow + timeout;
        int delayMs = initialDelayMs;
        while (true)
        {
            if (await condition()) return true;
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(Math.Min(delayMs, maxDelayMs));
            delayMs = Math.Min(delayMs * 2, maxDelayMs);
        }
    }
}

[CollectionDefinition("GTK designer")]
public sealed class GtkDesignerCollection : ICollectionFixture<GtkDesignerIde>;

/// <summary>The GtkDesigner package's manifest was read, accepted by the host and not disabled.</summary>
public sealed class GtkDesignerAddInTests() : AddInTestBase("GtkDesigner", "ICSharpCode.GtkDesigner.addin");
