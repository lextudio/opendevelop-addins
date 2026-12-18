using OpenDevelop.Profiler.Cpu;
using OpenDevelop.Profiler.Heap;
using OpenDevelop.Profiler.Insights;
using Xunit;

namespace OpenDevelop.Profiler.Tests;

/// <summary>The summaries a reader without a screen gets: where the weight is, whose code, when, and what keeps memory alive.</summary>
public class InsightsTests
{
    // Frames: 0 App.Main, 1 App.Load (user code), 2 System.String.Concat, 3 System.Buffer.Memmove, 4 App.Idle.
    static List<FrameInfo> Frames() =>
    [
        new("App.Main()", "App"), new("App.Load()", "App"), new("System.String.Concat(string, string)", "System.Private.CoreLib"),
        new("System.Buffer.Memmove(byte&, byte&, nuint)", "System.Private.CoreLib"), new("App.Idle()", "App"),
    ];

    // 400 samples on thread 1, 1 ms apart: 300 end in Memmove under Load -> Concat, 60 in Load itself, 40 in Idle.
    static CpuProfile Profile(IReadOnlyList<ProfileMarker>? markers = null)
    {
        var samples = new List<CpuSample>();
        for (var i = 0; i < 400; i++)
            samples.Add(new CpuSample(i, 1, SampleState.Managed, i < 300 ? [0, 1, 2, 3] : i < 360 ? [0, 1] : [0, 4]));
        return new CpuProfile(Frames(), samples, 400) { Markers = markers ?? [] };
    }

    static readonly ProfileFilter Filter = new() { JustMyCode = true, IsUserCode = f => f.Module == "App" };

    [Fact]
    public void Cpu_NamesTheHotFunctionItsCallersAndTheUserCodeResponsible()
    {
        var report = CpuInsights.Build(Profile(), Filter);

        Assert.Equal("cpu", report.Capture);
        Assert.Equal(400, report.Shown);
        var hottest = report.TopSelf[0];
        Assert.StartsWith("System.Buffer.Memmove", hottest.Name);
        Assert.Equal(0.75, hottest.Self, 3);
        // Innermost caller first, however Just My Code is set: an assistant needs the real names.
        Assert.Equal(new[] { "System.String.Concat(string, string)", "App.Load()", "App.Main()" }, hottest.CalledFrom);
        Assert.Equal(new CallerShare("System.String.Concat(string, string)", 1), Assert.Single(hottest.Callers));
        // Load's own cost is its body (60) plus the framework calls below it (300).
        var responsible = report.TopUserCode[0];
        Assert.Equal("App.Load()", responsible.Name);
        Assert.Equal(0.9, responsible.Own, 3);
        // Concat only passes its weight on to Memmove, so the path leaves it out.
        Assert.Equal(new[] { "App.Main()", "App.Load()", "System.Buffer.Memmove(byte&, byte&, nuint)" }, report.HotPath.Select(f => f.Name));
        Assert.Equal(0.75, report.ExternalShare, 3);
        Assert.Equal("System.Private.CoreLib", report.Modules[0].Module);
        Assert.False(report.Modules[0].UserCode);
        Assert.Equal("copying memory", report.Work[0].Kind);
        Assert.Equal(1, Assert.Single(report.Threads).ThreadId);
        Assert.Equal("whole capture, all threads, running samples only", report.Scope);
    }

    [Fact]
    public void Cpu_UserCodeCalledBackFromTheFrameworkIsNotChargedToItsCaller()
    {
        // Main -> framework dispatch -> Load: 90 samples in Load, 10 in the dispatcher itself.
        List<FrameInfo> frames = [new("App.Main()", "App"), new("System.Dispatcher.Run()", "WindowsBase"), new("App.Load()", "App")];
        var samples = new List<CpuSample>();
        for (var i = 0; i < 100; i++)
            samples.Add(new CpuSample(i, 1, SampleState.Managed, i < 90 ? [0, 1, 2] : [0, 1]));

        var responsible = CpuInsights.Build(new CpuProfile(frames, samples, 100), Filter).TopUserCode;

        Assert.Equal("App.Load()", responsible[0].Name);
        Assert.Equal(0.9, responsible[0].Own, 3);
        Assert.Equal("App.Main()", responsible[1].Name);
        Assert.Equal(0.1, responsible[1].Own, 3);
    }

    [Fact]
    public void Cpu_TheHotPathShowsRecursionAsOneStepAndStopsWhereLittleIsLeft()
    {
        // Main -> Visit x4 -> Load; one sample in forty leaves the path for Idle under the innermost Visit.
        List<FrameInfo> frames = [new("App.Main()", "App"), new("App.Visit()", "App"), new("App.Load()", "App"), new("App.Idle()", "App")];
        var samples = new List<CpuSample>();
        for (var i = 0; i < 400; i++)
            samples.Add(new CpuSample(i, 1, SampleState.Managed, i % 40 == 0 ? [0, 1, 1, 1, 1, 3] : [0, 1, 1, 1, 1, 2]));

        var path = CpuInsights.Build(new CpuProfile(frames, samples, 400), Filter).HotPath;

        Assert.Equal(new[] { "App.Main()", "App.Visit()", "App.Load()" }, path.Select(f => f.Name));
        Assert.Equal(new[] { 1, 4, 1 }, path.Select(f => f.Repeats));
        Assert.Equal(0.975, path[2].Total, 3);
    }

    [Fact]
    public void Cpu_FindingsSayWhatToLookAt()
    {
        var kinds = CpuInsights.Build(Profile(), Filter).Findings.Select(f => f.Kind).ToList();

        Assert.Contains("hot-function", kinds);
        Assert.Contains("user-code", kinds);
        Assert.Contains("external-code", kinds);
        Assert.Contains("work:copying memory", kinds);
        Assert.DoesNotContain("few-samples", kinds);
        Assert.DoesNotContain("one-thread", kinds); // a single thread is not a finding
        Assert.Contains(CpuInsights.Build(Profile(), new ProfileFilter { StartMs = 0, EndMs = 50 }).Findings, f => f.Kind == "few-samples");
    }

    [Fact]
    public void Cpu_SlicesFollowTheMarkers()
    {
        var report = CpuInsights.Build(Profile([new ProfileMarker(300, "loaded")]), Filter);

        Assert.Equal(2, report.Slices.Count);
        Assert.Equal("before the first marker", report.Slices[0].Label);
        Assert.Equal(0.75, report.Slices[0].Share, 3);
        Assert.StartsWith("System.Buffer.Memmove", report.Slices[0].Top[0].Name);
        Assert.Equal("from marker: loaded", report.Slices[1].Label);
        Assert.Equal("App.Load()", report.Slices[1].Top[0].Name);
        Assert.DoesNotContain(report.Findings, f => f.Kind == "burst");
    }

    [Fact]
    public void Cpu_WithoutMarkersOnlyABurstIsReported()
    {
        // Even load: nothing to report. Then one tenth of the time holds half of the samples.
        Assert.Empty(CpuInsights.Build(Profile(), Filter).Slices);
        var samples = new List<CpuSample>();
        for (var i = 0; i < 100; i++)
            samples.Add(new CpuSample(i * 10, 1, SampleState.Managed, [0, 4]));
        for (var i = 0; i < 100; i++)
            samples.Add(new CpuSample(500 + i, 1, SampleState.Managed, [0, 1]));
        var report = CpuInsights.Build(new CpuProfile(Frames(), samples, 1000), Filter);

        var burst = Assert.Single(report.Slices);
        Assert.Equal(500, burst.StartMs, 3);
        Assert.Equal("App.Load()", burst.Top[0].Name);
        Assert.Contains(report.Findings, f => f.Kind == "burst");
    }

    [Fact]
    public void Cpu_FunctionDetailGivesCallersAndCallees()
    {
        var detail = Assert.Single(CpuInsights.Function(Profile(), Filter, "concat"));

        Assert.Equal(0.75, detail.Total, 3);
        Assert.Equal("App.Load()", Assert.Single(detail.Callers).Name);
        Assert.StartsWith("System.Buffer.Memmove", Assert.Single(detail.Callees).Name);
        Assert.Empty(CpuInsights.Function(Profile(), Filter, "no such function"));
    }

    // Objects 0..2 are Byte[] (100 B, 1.2 MB, 2 MB); 3 is a Cache that references 1 and 2; 0 is garbage.
    static HeapSnapshot Heap(long extraArrays = 0)
    {
        var graph = new HeapGraph(
            ["Byte[]", "Cache"],
            nodeType: [0, 0, 0, 1],
            edgeStart: [0, 0, 0, 0, 2],
            edgeTo: [1, 2],
            roots: [3],
            rootKinds: ["Static field items"],
            nodeAddress: [1, 2, 3, 4],
            nodeSize: [100, 1_200_000, 2_000_000, 24]);
        return new HeapSnapshot([new("Byte[]", 3 + extraArrays, 3_200_100 + extraArrays * 1_000_000), new("Cache", 1, 24)], graph);
    }

    [Fact]
    public void Heap_SaysWhatIsLargeWhatGrewAndWhatKeepsItAlive()
    {
        var baseline = new HeapSnapshot([new("Byte[]", 1, 100), new("Cache", 1, 24)]);

        var report = HeapInsights.Build(Heap(), baseline);

        Assert.True(report.HasReferences);
        Assert.Equal(3_200_000, report.BytesDiff);
        // The cache keeps both big arrays alive, so it comes first; the arrays are what grew.
        Assert.Equal("Cache", report.Largest[0].Name);
        Assert.Equal(3_200_024, report.Largest[0].RetainedSize);
        var grown = Assert.Single(report.Grown);
        Assert.Equal("Byte[]", grown.Name);
        Assert.Equal(2, grown.CountDiff);
        Assert.Equal("Static field items -> Cache -> Byte[]", Assert.Single(grown.KeptAliveBy));
        Assert.Contains(grown.SizeClasses, c => c.MinSize == 1_000_000 && c.Count == 2);
        Assert.Equal("Cache", grown.ReferencedBy[0].TypeName);
        var kinds = report.Findings.Select(f => f.Kind).ToList();
        Assert.Contains("grown-type", kinds);
        Assert.Contains("heap-change", kinds);
        Assert.Contains("large-objects:Byte[]", kinds);
        Assert.Contains(report.Findings, f => f.Kind == "largest-retainer" && f.Text.Contains("Cache") && f.Text.Contains("0x4"));
        Assert.DoesNotContain("event-handlers", kinds);
        Assert.Contains(report.Findings, f => f.Kind == "grown-type" && f.Text.Contains("+2 objects") && f.Text.Contains("Static field items"));
    }

    [Fact]
    public void Heap_ATypeIsFoundByAPartOfItsName()
    {
        var type = HeapInsights.Type(Heap(), null, "byte");

        Assert.NotNull(type);
        Assert.Equal("Byte[]", type.Name);
        Assert.Equal(0, type.CountDiff);
        Assert.Single(type.KeptAliveBy);
        Assert.Null(HeapInsights.Type(Heap(), null, "Missing"));
        // Totals only: nothing about references, and it says so.
        var totals = HeapInsights.Build(new HeapSnapshot([new("Byte[]", 1, 100)]));
        Assert.Contains(totals.Findings, f => f.Kind == "no-references");
        Assert.Empty(totals.Largest[0].KeptAliveBy);
    }

    [Fact]
    public void Dump_GroupsThreadsByWhereTheyStandAndNamesExceptions()
    {
        var waiting = Enumerable.Range(1, 5).Select(id => new OpenDevelop.Profiler.Dump.DumpThread(
            id, (uint)id, "Background", null, ["System.Threading.Monitor.Wait(object, int)", "App.Worker.Take()"]));
        var failed = new OpenDevelop.Profiler.Dump.DumpThread(9, 9, "Running", "System.InvalidOperationException: broken", ["App.Load()", "App.Main()"]);
        var dump = new OpenDevelop.Profiler.Dump.DumpReport(
            new("10.0.0", "arm64", "macOS", 1), new HeapSnapshot([new("Byte[]", 1, 100)]), new ContentInsights(), [.. waiting, failed]);

        var report = HeapInsights.Build(dump);

        Assert.Equal(6, report.Threads);
        Assert.Equal(5, report.ThreadsByTopFrame[0].Threads);
        Assert.Equal("App.Worker.Take()", report.ThreadsByTopFrame[0].Stack[1]);
        Assert.Equal(9, Assert.Single(report.Exceptions).ManagedId);
        Assert.Contains(report.Findings, f => f.Kind == "blocked-threads" && f.Text.StartsWith("5 threads"));
        Assert.Contains(report.Findings, f => f.Kind == "exception" && f.Text.Contains("InvalidOperationException") && f.Text.Contains("App.Load()"));
        Assert.Equal(100, report.Heap.Bytes);
    }
}
