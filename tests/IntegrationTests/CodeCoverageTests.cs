using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Code Coverage add-in in the installed IDE, which provides the Unit Testing add-in it extends: the Test menu item,
/// the pad's toolbar, and coverage runs through AltCover with results, editor markers and clearing. Moved from the
/// OpenDevelop repository's integration suite with the add-in.
/// </summary>
public sealed class CodeCoverageTests() : AddInTestBase("CodeCoverage", "CodeCoverage.addin")
{
    static string FixturePath(params string[] parts)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string candidate = Path.Combine([d.FullName, "tests", "fixtures", .. parts]);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Could not locate tests/fixtures/" + string.Join('/', parts));
    }

    static string SampleTestProjectPath => FixturePath("SampleTestProject", "SampleTestProject.csproj");
    static string CoverageFixtureSolutionPath => FixturePath("CoverageFixture", "CoverageFixture.sln");

    static JsonElement? FindTest(JsonElement node, string displayName)
    {
        var name = node.TryGetProperty("displayName", out var n) ? n.GetString() : null;
        // Method nodes report the fully qualified test name (SampleTestProject.PassTests.AlwaysPasses); match either.
        if (name == displayName || (name != null && name.EndsWith("." + displayName, StringComparison.Ordinal)))
            return node;
        if (node.TryGetProperty("nestedTests", out var kids))
        {
            foreach (var kid in kids.EnumerateArray())
            {
                var found = FindTest(kid, displayName);
                if (found.HasValue)
                    return found;
            }
        }
        return null;
    }

    async Task OpenAndDiscoverAsync(string solution, string testName)
    {
        await Ide.InvokeAsync("od.open-solution", solution);
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            var tree = await Ide.InvokeAsync("od.unit-test.tree");
            if (tree.GetProperty("tests").GetArrayLength() > 0 && FindTest(tree.GetProperty("tests")[0], testName).HasValue)
                return;
            await Task.Delay(1000);
        }
        throw new TimeoutException($"{testName} was not discovered within 90s.\n{Ide.Output}");
    }

    static async Task<bool> PollUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return true;
            await Task.Delay(250);
        }
        return await condition();
    }

    static JsonElement Ok(JsonElement result)
    {
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        return result;
    }

    static string[] Headers(JsonElement items) =>
        items.EnumerateArray().Select(i => i.GetProperty("header").GetString() ?? "").ToArray();

    static JsonElement Entry(JsonElement items, string header) =>
        items.EnumerateArray().Single(i => i.GetProperty("header").GetString() == header);

    [Fact]
    public async Task CodeCoverageService_IsAvailable()
    {
        var result = await Ide.InvokeAsync("od.code-coverage.status");
        Assert.True(result.GetProperty("available").GetBoolean(), result.ToString());
    }

    /// <summary>Tools &gt; Options &gt; Tools &gt; Code Coverage shows the add-in's colour page as an OptionsPage.</summary>
    [Fact]
    public async Task OptionsPage_ShowsTheColourList()
    {
        var page = await Ide.InvokeAsync("od.options.extension-options-page", "ICSharpCode.CodeCoverage.CodeCoverageOptionsPage", "displayItemsListBox", "");
        Assert.True(page.GetProperty("success").GetBoolean(), page.ToString());
        Assert.Contains("Items.Count:3", page.GetProperty("value").GetString());
    }

    // Analysis > Test is created by the Unit Testing extension; Code Coverage inserts its item after Run All. With a
    // solution open and no run going, the run commands are enabled and Stop is not.
    [Fact]
    public async Task TestMenu_ListsTheRunCommands_WithCodeCoverageAfterRunAll()
    {
        await OpenAndDiscoverAsync(SampleTestProjectPath, "AlwaysPasses");

        var analysis = Ok(await Ide.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Analysis"));
        var test = Entry(analysis.GetProperty("items"), "_Test");
        Assert.True(test.GetProperty("visible").GetBoolean(), test.ToString());
        var items = test.GetProperty("items");
        Assert.Equal(new[] { "Run all tests", "Run all tests with code coverage", "Run tests in current project", "Stop tests" }, Headers(items));
        Assert.True(Entry(items, "Run all tests").GetProperty("enabled").GetBoolean(), items.ToString());
        Assert.True(Entry(items, "Run all tests with code coverage").GetProperty("enabled").GetBoolean(), items.ToString());
        Assert.False(Entry(items, "Stop tests").GetProperty("enabled").GetBoolean(), items.ToString());
    }

    // Run with Code Coverage sits on the Unit Tests pad's toolbar between the pad's own Run and Stop buttons: its toolbar
    // placement carries that position (CommandPlacement.WithInsertPosition).
    [Fact]
    public async Task UnitTestsPadToolBar_PutsRunWithCodeCoverageBetweenRunAndStop()
    {
        var items = Ok(await Ide.InvokeAsync("od.pad-toolbar.describe", "ICSharpCode.UnitTesting.UnitTestsPad")).GetProperty("items");
        var tips = items.EnumerateArray().Select(i => i.TryGetProperty("toolTip", out var tip) ? tip.GetString() : null).ToList();
        int run = tips.IndexOf("Run tests");
        Assert.True(run >= 0, items.ToString());
        Assert.Equal(new[] { "Run tests", "Run with code coverage", "Stop tests" }, tips.Skip(run).Take(3).ToArray());
    }

    // The Code Coverage pad's toolbar: the toggle, then the Display Options drop-down with two check boxes, which follow
    // the options and flip when clicked.
    [Fact]
    public async Task CodeCoveragePad_DisplayOptionsDropDown_TogglesItsCheckBoxes()
    {
        const string pad = "ICSharpCode.CodeCoverage.CodeCoveragePad";
        var toolBar = Ok(await Ide.InvokeAsync("od.pad-toolbar.describe", pad)).GetProperty("items");
        Assert.Equal(new[] { "CheckBox", "Separator", "DropDown" },
            toolBar.EnumerateArray().Select(i => i.GetProperty("kind").GetString()).ToArray());
        Assert.Equal("Toggle Code Coverage", toolBar[0].GetProperty("toolTip").GetString());
        var dropDown = toolBar[2];
        Assert.Equal("Display Options", dropDown.GetProperty("toolTip").GetString());
        Assert.True(new[] { "Show Visit Count", "Show Source Code" }.SequenceEqual(Headers(dropDown.GetProperty("items"))), dropDown.ToString());

        bool before = Entry(dropDown.GetProperty("items"), "Show Visit Count").GetProperty("isChecked").GetBoolean();
        var clicked = Ok(await Ide.InvokeAsync("od.pad-toolbar.click-drop-down-item", pad, "Display Options", "Show Visit Count"));
        Assert.True(clicked.GetProperty("executed").GetBoolean(), clicked.ToString());
        // The command (a ToggleCommand) reports its new check state asynchronously; the menu item follows.
        Assert.True(await PollUntilAsync(async () =>
        {
            var after = Ok(await Ide.InvokeAsync("od.pad-toolbar.describe", pad)).GetProperty("items")[2];
            return Entry(after.GetProperty("items"), "Show Visit Count").GetProperty("isChecked").GetBoolean() == !before;
        }, TimeSpan.FromSeconds(10)), "Show Visit Count did not show its new state.");
    }

    [Fact]
    public async Task RunWithCodeCoverage_ProducesModuleResultsAndCanBeCleared()
    {
        await OpenAndDiscoverAsync(SampleTestProjectPath, "AlwaysPasses");
        await Ide.InvokeAsync("od.code-coverage.clear");

        var runResult = await Ide.InvokeAsync("od.code-coverage.run", 180);
        Assert.True(runResult.GetProperty("started").GetBoolean(), runResult.ToString());
        Assert.True(runResult.GetProperty("completed").GetBoolean(), $"Code coverage run did not complete within timeout: {runResult}\n{Ide.Output}");

        var results = await Ide.InvokeAsync("od.code-coverage.results");
        Assert.True(results.GetProperty("available").GetBoolean());
        var modules = results.GetProperty("modules");
        Assert.True(modules.GetArrayLength() > 0, "Expected at least one instrumented module in the coverage results.");
        // Modules without locally resolvable source spans can have zero computed length although AltCover reports
        // visited sequence or branch points.
        Assert.True(modules.EnumerateArray().Any(m => m.GetProperty("visitedCodeLength").GetInt32() > 0
            || m.GetProperty("branchCoveragePercent").GetDecimal() > 0), "Expected a module with visited code: " + modules);

        // A coverage run still goes through the normal test result pipeline, so the Unit Tests pad shows pass and fail.
        var root = (await Ide.InvokeAsync("od.unit-test.tree")).GetProperty("tests")[0];
        var passing = FindTest(root, "AlwaysPasses");
        var failing = FindTest(root, "AlwaysFails");
        Assert.True(passing.HasValue && failing.HasValue, root.ToString());
        Assert.Equal("Success", passing.Value.GetProperty("result").GetString());
        Assert.Equal("Failure", failing.Value.GetProperty("result").GetString());

        Assert.True((await Ide.InvokeAsync("od.code-coverage.clear")).GetProperty("success").GetBoolean());
        Assert.Equal(0, (await Ide.InvokeAsync("od.code-coverage.results")).GetProperty("modules").GetArrayLength());
    }

    [Fact]
    public async Task CodeCoverageRun_AddsEditorMarkersOnOpenSourceFile()
    {
        // The test project references CoverageLib; AltCover instruments the referenced assemblies, not the test project's
        // own, so only the library's source carries coverage.
        await OpenAndDiscoverAsync(CoverageFixtureSolutionPath, "Add_ReturnsSum");

        // Calculator.cs must be open when the results land: only open views are painted then.
        var sourcePath = Path.Combine(Path.GetDirectoryName(CoverageFixtureSolutionPath)!, "CoverageLib", "Calculator.cs");
        Assert.True((await Ide.InvokeAsync("od.open-file", sourcePath)).GetProperty("opened").GetBoolean(), $"Failed to open {sourcePath}");

        var runResult = await Ide.InvokeAsync("od.code-coverage.run", 180);
        Assert.True(runResult.GetProperty("completed").GetBoolean(), runResult + "\n" + Ide.Output);

        // The run brings the Code Coverage pad to the front, which leaves no active view; reactivate the source file.
        Assert.True((await Ide.InvokeAsync("od.open-file", sourcePath)).GetProperty("opened").GetBoolean());

        JsonElement markers = default;
        Assert.True(await PollUntilAsync(async () =>
        {
            markers = await Ide.InvokeAsync("od.code-coverage.editor-markers");
            return markers.TryGetProperty("markerCount", out var count) && count.GetInt32() > 0;
        }, TimeSpan.FromSeconds(30)), "Code-coverage editor markers never appeared: " + markers);
        Assert.Equal(sourcePath, markers.GetProperty("fileName").GetString());
        Assert.True(markers.GetProperty("markerServiceAvailable").GetBoolean());
        Assert.True(markers.GetProperty("coloredMarkerCount").GetInt32() > 0, "Expected colored (visited) markers: " + markers);

        // The editor's lens says how much of each method the tests ran.
        Assert.True(await PollUntilAsync(async () => (await Ide.GetUITreeTextAsync()).Contains("100% covered"), TimeSpan.FromSeconds(30)),
            "The coverage lens never appeared.\n" + Ide.Output);
    }
}
