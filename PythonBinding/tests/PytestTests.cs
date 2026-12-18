using System.Text.Json.Nodes;
using OpenDevelop.Extensibility.Testing;
using OpenDevelop.PythonBinding;
using Xunit;

#pragma warning disable ODEXT003

public sealed class PytestTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-pytest-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    static JsonObject Item(string nodeId, string name, string? originalName = null, int line = 1)
        => new() { ["event"] = "item", ["nodeid"] = nodeId, ["name"] = name, ["originalname"] = originalName ?? name, ["file"] = "/p/" + nodeId.Split("::")[0], ["line"] = line };

    [Fact]
    public void Tree_GroupsFoldersFilesClassesAndTheCasesOfParameterizedTests()
    {
        var tree = PytestReport.Tree("/p", [
            Item("test_top.py::test_one", "test_one", line: 3),
            Item("tests/unit/test_math.py::TestAdd::test_add[1-2]", "test_add[1-2]", "test_add", 7),
            Item("tests/unit/test_math.py::TestAdd::test_add[3-4]", "test_add[3-4]", "test_add", 7),
            Item("tests/unit/test_math.py::test_plain", "test_plain", line: 12),
            new JsonObject { ["event"] = "finished" },
        ]);

        Assert.Equal(["test_top.py", "tests"], tree.Select(i => i.Id));
        var top = tree[0];
        Assert.Equal((TestItemKind.File, "/p/test_top.py"), (top.Kind, top.FilePath));
        Assert.Equal(("test_top.py::test_one", "test_one", TestItemKind.Method, 3), (top.Children[0].Id, top.Children[0].Label, top.Children[0].Kind, top.Children[0].Line));

        var unit = Assert.Single(tree[1].Children);
        Assert.Equal(("tests/unit", "unit", TestItemKind.Folder), (unit.Id, unit.Label, unit.Kind));
        var file = Assert.Single(unit.Children);
        Assert.Equal(("tests/unit/test_math.py", "test_math.py"), (file.Id, file.Label));
        Assert.Equal(["tests/unit/test_math.py::TestAdd", "tests/unit/test_math.py::test_plain"], file.Children.Select(c => c.Id));
        var test = Assert.Single(file.Children[0].Children);
        // The parameterized test is selected by its node id without parameters; its cases by their own.
        Assert.Equal(("tests/unit/test_math.py::TestAdd::test_add", "test_add", TestItemKind.Method, 7), (test.Id, test.Label, test.Kind, test.Line));
        Assert.Equal(["[1-2]", "[3-4]"], test.Children.Select(c => c.Label));
        Assert.All(test.Children, c => Assert.Equal(TestItemKind.Case, c.Kind));
        Assert.Equal("tests/unit/test_math.py::TestAdd::test_add[3-4]", test.Children[1].Id);
    }

    [Fact]
    public void Results_MapOutcomesMessagesAndPlaces()
    {
        var failed = PytestReport.ToResult(new JsonObject {
            ["event"] = "result", ["nodeid"] = "t.py::test_x", ["outcome"] = "failed", ["duration"] = 0.25,
            ["message"] = "assert 1 == 2", ["longrepr"] = "trace", ["file"] = "/p/t.py", ["line"] = 4,
        })!;
        Assert.Equal((TestOutcome.Failed, TimeSpan.FromMilliseconds(250), "assert 1 == 2", "trace", "/p/t.py", 4),
            (failed.Outcome, failed.Duration, failed.Message, failed.StackTrace, failed.FilePath, failed.Line));
        Assert.Equal(TestOutcome.Errored, PytestReport.ToResult(new JsonObject { ["event"] = "result", ["nodeid"] = "a", ["outcome"] = "errored" })!.Outcome);
        Assert.Equal(TestOutcome.Skipped, PytestReport.ToResult(new JsonObject { ["event"] = "result", ["nodeid"] = "a", ["outcome"] = "skipped" })!.Outcome);
        Assert.Null(PytestReport.ToResult(new JsonObject { ["event"] = "started", ["nodeid"] = "a" }));
        Assert.Null(PytestReport.Parse("not json"));
    }

    [Fact]
    public void Environment_PutsThePluginAndTheSearchPathsOnPythonPath()
    {
        Assert.True(File.Exists(Path.Combine(PytestRun.PluginFolder, PytestTestProvider.PluginModule + ".py")));
        var variables = PytestRun.Variables(["/p/src"]);
        string[] path = variables["PYTHONPATH"].Split(Path.PathSeparator);
        Assert.Equal([PytestRun.PluginFolder, "/p/src"], path.Take(2));
    }

    // The plugin with a real pytest: set OD_PYTEST_TEST_PYTHON to an interpreter that has it.
    [Fact]
    public async Task Plugin_ReportsCollectionAndResults_OfARealPytest()
    {
        string? python = Environment.GetEnvironmentVariable("OD_PYTEST_TEST_PYTHON");
        Assert.SkipWhen(string.IsNullOrEmpty(python), "OD_PYTEST_TEST_PYTHON names no interpreter with pytest.");
        var ct = TestContext.Current.CancellationToken;
        File.WriteAllText(Path.Combine(root, "test_sample.py"), """
            import pytest

            def test_ok():
                assert True

            def test_bad():
                assert 1 == 2

            @pytest.mark.parametrize("n", [1, 2])
            def test_even(n):
                assert n % 2 == 0

            @pytest.mark.skip(reason="not today")
            def test_skipped():
                pass
            """);
        var run = new PytestRun(python!, root, PytestRun.Variables([]));

        string collected = Path.Combine(root, "collect.jsonl");
        Assert.Equal(0, await run.RunAsync(["--collect-only", "-q"], collected, _ => { }, ct));
        var file = Assert.Single(PytestReport.Tree(root, PytestReport.Read(collected)));
        Assert.Equal(["test_ok", "test_bad", "test_even", "test_skipped"], file.Children.Select(c => c.Label));
        // pytest gives the real path (on macOS the temporary folder is under /private).
        Assert.Equal("test_sample.py", Path.GetFileName(file.Children[1].FilePath));
        Assert.Equal(6, file.Children[1].Line);
        Assert.Equal(["[1]", "[2]"], file.Children[2].Children.Select(c => c.Label));

        string results = Path.Combine(root, "run.jsonl");
        var output = new List<string>();
        Assert.Equal(1, await run.RunAsync(["-q", "test_sample.py::test_bad", "test_sample.py::test_even", "test_sample.py::test_skipped"], results, output.Add, ct));
        var reports = PytestReport.Read(results).Select(PytestReport.ToResult).OfType<TestResultReport>().ToDictionary(r => r.TestId);
        Assert.Equal(4, reports.Count);
        var bad = reports["test_sample.py::test_bad"];
        Assert.Equal((TestOutcome.Failed, "test_sample.py", 7), (bad.Outcome, Path.GetFileName(bad.FilePath), bad.Line));
        Assert.Contains("assert 1 == 2", bad.Message);
        Assert.Equal(TestOutcome.Failed, reports["test_sample.py::test_even[1]"].Outcome);
        Assert.Equal(TestOutcome.Passed, reports["test_sample.py::test_even[2]"].Outcome);
        Assert.Equal((TestOutcome.Skipped, "not today"), (reports["test_sample.py::test_skipped"].Outcome, reports["test_sample.py::test_skipped"].Message));
        Assert.Equal("finished", (string?)PytestReport.Read(results)[^1]["event"]);
    }
}
