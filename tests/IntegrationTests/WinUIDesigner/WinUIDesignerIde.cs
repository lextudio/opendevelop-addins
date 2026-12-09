using System.Text;
using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// One installed OpenDevelop with the WinUIXamlDesigner package, shared by the WinUI/Uno designer journeys (moved here
/// from OpenDevelop's integration suite). It offers the part of that suite's application fixture the journeys use:
/// actions, solution helpers, native pointer input, polling and the fixture paths under tests/fixtures. The designer's
/// backend follows <c>OD_WINUI_RUNTIME</c> of the test process, which is passed on to the IDE.
/// </summary>
public sealed class WinUIDesignerIde : IAsyncLifetime
{
    public const string Package = "WinUIXamlDesigner";

    AddInIde ide = null!;

    public async ValueTask InitializeAsync() => ide = await AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_WINUI_RUNTIME"] = Environment.GetEnvironmentVariable("OD_WINUI_RUNTIME"),
        ["PROGPU_WPF_TRACE_INPUT"] = Environment.GetEnvironmentVariable("PROGPU_WPF_TRACE_INPUT"),
    });

    public async ValueTask DisposeAsync() => await ide.DisposeAsync();

    public string Output => ide.Output;

    public static string RepositoryRoot
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "addins.txt"))) return d.FullName;
            throw new DirectoryNotFoundException("addins.txt was not found above " + AppContext.BaseDirectory);
        }
    }

    static string Fixture(params string[] parts)
    {
        var path = Path.Combine([RepositoryRoot, "tests", "fixtures", .. parts]);
        return File.Exists(path) ? path : throw new FileNotFoundException("Could not locate " + path);
    }

    public string UnoXamlSampleSolutionPath => Fixture("WinUIDesignerFixture", "Uno", "UnoXamlSample.slnx");
    public string WinUISampleSolutionPath => Fixture("WinUIDesignerFixture", "Microsoft", "WinUISample.slnx");
    public string UnoHotReloadFixturePath => Fixture("UnoHotReloadFixture", "UnoHotReloadFixture.slnx");

    /// <summary>The optional WinUI-Gallery checkout: OD_WINUI_GALLERY_ROOT, else a sibling "WinUI-Gallery" directory at
    /// any ancestor of the test binary. Null when there is none; the Gallery journeys then skip.</summary>
    public string? WinUIGalleryRoot
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("OD_WINUI_GALLERY_ROOT");
            if (!string.IsNullOrWhiteSpace(configured))
                return File.Exists(Path.Combine(configured, "WinUIGallery.slnx")) ? configured : null;
            for (var dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
            {
                var candidate = Path.Combine(dir, "WinUI-Gallery");
                if (File.Exists(Path.Combine(candidate, "WinUIGallery.slnx"))) return candidate;
            }
            return null;
        }
    }

    public Task<JsonElement> InvokeAsync(string action, params object[] args) => ide.InvokeAsync(action, args);

    public async Task EnsureSolutionOpenAsync(string path)
    {
        var status = await InvokeAsync("od.solution.status");
        string? current = status.TryGetProperty("path", out var p) ? p.GetString() : null;
        if (!string.Equals(current, path, StringComparison.Ordinal))
            await InvokeAsync("od.open-solution", path);
    }

    public Task<JsonElement> ReopenSolutionAsync(string path) => InvokeAsync("od.open-solution", path);

    /// <summary>Assertion message for a build that did not come out as expected: the build's result, the Error List and
    /// the tail of the Output pad. Call it only on the failure path.</summary>
    public async Task<string> DescribeBuildAsync(JsonElement buildResult)
    {
        var description = new StringBuilder();
        description.AppendLine("Build did not produce the expected result.");
        description.AppendLine("od.build-solution returned: " + buildResult);
        try { description.AppendLine("Error List: " + await InvokeAsync("od.error-list")); }
        catch (Exception ex) { description.AppendLine("Error List unavailable: " + ex.Message); }
        try
        {
            var output = await InvokeAsync("od.output-text");
            var text = (output.TryGetProperty("text", out var value) ? value.GetString() : output.ToString()) ?? "";
            description.AppendLine("Output pad:");
            description.AppendLine(text.Length <= 4000 ? text : "...(truncated)..." + text[^4000..]);
        }
        catch (Exception ex) { description.AppendLine("Output pad unavailable: " + ex.Message); }
        return description.ToString();
    }

    /// <summary>The LibreWPF input-trace lines ("ProGPU WPF input ...") of the IDE's output, when the test process runs with
    /// PROGPU_WPF_TRACE_INPUT=1 (passed on to the IDE).</summary>
    public string InputTraceTail(int lines = 40)
    {
        if (Environment.GetEnvironmentVariable("PROGPU_WPF_TRACE_INPUT") is not ("1" or "true"))
            return "(LibreWPF input trace off: set PROGPU_WPF_TRACE_INPUT=1)";
        var trace = Output.Split('\n').Where(line => line.Contains("ProGPU WPF input", StringComparison.Ordinal)).TakeLast(lines).ToList();
        return trace.Count == 0 ? "(no LibreWPF input-trace lines)" : "LibreWPF input trace (last " + trace.Count + "):\n" + string.Join("\n", trace);
    }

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
        throw new InvalidOperationException("OpenDevelop could not be brought to the OS foreground before pointer input: " + activation);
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

    /// <summary>The move/release half of a decomposed native drag, in evenly spaced points.</summary>
    public async Task DragPointerInStepsAsync(double fromX, double fromY, double toX, double toY, int steps = 6, int stepDelayMs = 80)
    {
        for (var step = 1; step <= steps; step++)
        {
            var t = step / (double)steps;
            var moved = await DragMovePointerAsync(fromX + (toX - fromX) * t, fromY + (toY - fromY) * t);
            if (!moved.GetProperty("ok").GetBoolean())
                throw new InvalidOperationException("ui/actions/drag-move failed: " + moved);
            await Task.Delay(stepDelayMs);
        }
        var released = await ReleasePointerAsync(toX, toY);
        if (!released.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException("ui/actions/release failed: " + released);
    }

    /// <summary>One whole native drag gesture (ui/actions/drag), after bringing the window to the foreground.</summary>
    public async Task<JsonElement> DragPointerAsync(double fromX, double fromY, double toX, double toY, int steps = 6)
    {
        await EnsureForegroundAsync();
        return await ide.PostUiActionAsync("drag", new { global = true, fromX, fromY, toX, toY, steps });
    }

    /// <summary>The surface-geometry invariant of every visual designer: the selection encloses the selected element and
    /// the resize handle is its bottom right corner.</summary>
    public static void AssertSurfaceGeometryConsistent(JsonElement geometry, string label)
    {
        static (double x, double y, double width, double height) Bounds(JsonElement value, string name)
            => (value.GetProperty(name).GetProperty("x").GetDouble(),
                value.GetProperty(name).GetProperty("y").GetDouble(),
                value.GetProperty(name).GetProperty("width").GetDouble(),
                value.GetProperty(name).GetProperty("height").GetDouble());

        var element = Bounds(geometry, "element");
        var selection = Bounds(geometry, "selection");
        var handleX = geometry.GetProperty("handle").GetProperty("x").GetDouble();
        var handleY = geometry.GetProperty("handle").GetProperty("y").GetDouble();
        Assert.True(element.width > 0 && element.height > 0, label + ": selected element has zero size: " + geometry);
        Assert.True(Math.Abs(selection.x - element.x) <= 1 && Math.Abs(selection.y - element.y) <= 1
            && Math.Abs(selection.width - element.width) <= 1 && Math.Abs(selection.height - element.height) <= 1,
            label + ": selection outline drifted from rendered element.\nelement=" + element + "\nselection=" + selection + "\n" + geometry);
        Assert.True(Math.Abs(handleX - (element.x + element.width)) <= 2 && Math.Abs(handleY - (element.y + element.height)) <= 2,
            label + ": resize handle not at element bottom-right.\nelement=" + element + "\nhandle=(" + handleX + "," + handleY + ")\n" + geometry);
    }
}

[CollectionDefinition("WinUI designer")]
public sealed class WinUIDesignerCollection : ICollectionFixture<WinUIDesignerIde>;

/// <summary>A separate IDE with the WinUIXamlDesigner package, its own configuration directory and environment (the
/// host-selection journeys start one per stored preference).</summary>
internal sealed class IsolatedIde : IDisposable
{
    readonly AddInIde ide;

    IsolatedIde(AddInIde ide) => this.ide = ide;

    public string Output => ide.Output;

    public static Task<IsolatedIde> StartAsync(string configDir) => StartAsync(configDir, new Dictionary<string, string?>());

    public static async Task<IsolatedIde> StartAsync(string configDir, IReadOnlyDictionary<string, string?> environment)
        => new(await AddInIde.StartAsync(WinUIDesignerIde.Package, configDir, environment));

    public Task<JsonElement> InvokeAsync(string action, params object[] args) => ide.InvokeAsync(action, args);

    public void Dispose() => ide.DisposeAsync().AsTask().GetAwaiter().GetResult();
}

public sealed class WinUIDesignerAddInTests() : AddInTestBase(WinUIDesignerIde.Package, "ICSharpCode.WinUIXamlDesigner.addin");
