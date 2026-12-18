using OpenDevelop.Profiler.Cpu;
using OpenDevelop.Profiler.Heap;
using Xunit;

namespace OpenDevelop.Profiler.Tests;

/// <summary>Cut-off stacks, the external-code share, capture markers, and the heap's size classes and root paths.</summary>
public class ReportGapsTests
{
    const int Limit = TruncatedStacks.MinimumLimit;

    // Frames 0..3 are the thread's usual chain (Start, Main, Loop, Render); 4 is a recursive visitor.
    static List<FrameInfo> Frames() =>
    [
        new("Start()", "App"), new("Main()", "App"), new("Loop()", "App"), new("Render()", "App"), new("Visit()", "App"),
    ];

    static int[] Deep(params int[] head) => head.Concat(Enumerable.Repeat(4, Limit - head.Length)).ToArray();

    [Fact]
    public void TruncatedStacks_PutsBackTheCallersOfAStackThatStartsOnTheThreadsUsualChain()
    {
        var frames = Frames();
        var samples = new List<CpuSample>
        {
            new(0, 1, SampleState.Managed, [0, 1, 2, 3]),
            new(1, 1, SampleState.Managed, [0, 1, 2, 3]),
            new(2, 1, SampleState.Managed, [0, 1, 2]),
            new(3, 1, SampleState.Managed, Deep(2, 3)), // cut off above Loop
        };

        Assert.Equal(1, TruncatedStacks.Repair(frames, samples));

        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, samples[3].Stack.Take(5));
        Assert.Equal(Limit + 2, samples[3].Stack.Length);
        Assert.Equal(5, frames.Count); // no marker frame was needed
        Assert.Equal(new[] { 0, 1, 2, 3 }, samples[0].Stack);
    }

    [Fact]
    public void TruncatedStacks_HangsAStackOfUnknownCallersBelowTheEntryFrameUnderAMarker()
    {
        var frames = Frames();
        var samples = new List<CpuSample>
        {
            new(0, 1, SampleState.Managed, [0, 1, 2]),
            new(1, 1, SampleState.Managed, [0, 1, 2]),
            new(2, 1, SampleState.Managed, Deep()), // nothing but the visitor
            new(3, 2, SampleState.Managed, Deep()), // a thread with no complete stack is left alone
        };

        Assert.Equal(1, TruncatedStacks.Repair(frames, samples));

        Assert.Equal(TruncatedStacks.FrameName, frames[5].Method);
        Assert.Equal(new[] { 0, 5, 4 }, samples[2].Stack.Take(3));
        Assert.Equal(Limit, samples[3].Stack.Length);
        var root = new CpuProfile(frames, samples, 3).BuildCallTree(new ProfileFilter { ThreadId = 1 });
        Assert.Equal(0, Assert.Single(root.Children).FrameId); // one root again
    }

    [Fact]
    public void TruncatedStacks_LeavesACaptureWithoutDeepStacksAlone()
    {
        var frames = Frames();
        var samples = new List<CpuSample>
        {
            new(0, 1, SampleState.Managed, [0, 1]),
            new(1, 1, SampleState.Managed, [0, 1]),
            new(2, 1, SampleState.Managed, [2, 3, 4]), // the deepest stack, but far below any sampler limit
        };

        Assert.Equal(0, TruncatedStacks.Repair(frames, samples));
        Assert.Equal(new[] { 2, 3, 4 }, samples[2].Stack);
    }

    [Fact]
    public void ExternalCodeSelf_CountsTheSamplesThatEndInFoldedCode()
    {
        var profile = new CpuProfile(
            [new("App.Main()", "App"), new("System.Wait()", "System.Private.CoreLib")],
            [
                new CpuSample(0, 1, SampleState.Managed, [0, 1]),
                new CpuSample(1, 1, SampleState.Managed, [0, 1]),
                new CpuSample(2, 1, SampleState.Managed, [0]),
                new CpuSample(3, 1, SampleState.External, [0, 1]),
            ],
            durationMs: 3);
        Func<FrameInfo, bool> isApp = f => f.Module == "App";

        Assert.Equal((2, 3), profile.ExternalCodeSelf(new ProfileFilter { JustMyCode = true, IsUserCode = isApp }));
        Assert.Equal((0, 3), profile.ExternalCodeSelf(ProfileFilter.Default)); // nothing is folded without Just My Code
    }

    [Fact]
    public void CaptureMarkers_AreReadBackOnTheProfilesClock()
    {
        var directory = Directory.CreateTempSubdirectory("od-profiler-markers").FullName;
        try
        {
            var start = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
            CaptureMarkers.Add(directory, "second", start.AddMilliseconds(2500));
            CaptureMarkers.Add(directory, "first", start.AddMilliseconds(1500));
            CaptureMarkers.Add(directory, "before the first sample", start.AddMilliseconds(100));
            CaptureMarkers.Add(directory, "after the last", start.AddMilliseconds(9000));

            // The first sample was taken 500 ms into the session and the samples span 3 s.
            var markers = CaptureMarkers.Load(Path.Combine(directory, "cpu.nettrace"), start, originMs: 500, durationMs: 3000);

            Assert.Equal(new[] { "first", "second" }, markers.Select(m => m.Label));
            Assert.Equal(1000, markers[0].TimeMs, 3);
            Assert.Equal(2000, markers[1].TimeMs, 3);
            Assert.Empty(CaptureMarkers.Load(Path.Combine(directory, "missing", "cpu.nettrace"), start, 0, 3000));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Objects 0..4 are Byte[] of 100 B, 5 KB, 1.2 MB, 1.2 MB and 20 MB; object 5 is a Holder that references 2 and 4.
    // Roots: the holder through a static field and through a handle, object 3 from a stack; 0 and 1 are garbage.
    static HeapGraph Heap() => new(
        ["Byte[]", "Holder"],
        nodeType: [0, 0, 0, 0, 0, 1],
        edgeStart: [0, 0, 0, 0, 0, 0, 2],
        edgeTo: [2, 4],
        roots: [5, 5, 3],
        rootKinds: ["Handle (Pinning)", "Static field App.Cache.items", "Stack"],
        nodeAddress: [1, 2, 3, 4, 5, 6],
        nodeSize: [100, 5_000, 1_200_000, 1_200_000, 20_000_000, 24]);

    [Fact]
    public void SizeClasses_SplitATypeByOwnSizeLargestFirst()
    {
        var classes = Heap().SizeClasses("Byte[]");

        Assert.Equal(
            new[] { new SizeClass(10_000_000, 1, 20_000_000), new SizeClass(1_000_000, 2, 2_400_000), new SizeClass(1_000, 1, 5_000), new SizeClass(0, 1, 100) },
            classes);
        Assert.Empty(Heap().SizeClasses("Missing"));
    }

    [Fact]
    public void Instances_CanBeLimitedToASizeClass()
    {
        var graph = Heap();

        Assert.Equal(new ulong[] { 3, 4 }, graph.Instances("Byte[]", 10, 1_000_000, 10_000_000).Select(i => i.Address).Order());
        Assert.Equal(3, graph.Instances("Byte[]", 10).Count); // the reachable ones, of any size
    }

    [Fact]
    public void PathsToRoot_GiveOnePathPerKindOfRootStaticFieldsFirst()
    {
        var graph = Heap();

        var paths = graph.PathsToRoot("Byte[]");

        Assert.Equal(new[] { "Static field App.Cache.items", "Stack", "Handle (Pinning)" }, paths.Select(p => p.RootKind));
        Assert.Equal(new[] { "Holder", "Byte[]" }, paths[0].Types);
        Assert.Equal(new[] { "Byte[]" }, paths[1].Types);
        // One object: only the roots that reach it.
        Assert.Equal(new[] { "Stack" }, graph.PathsToRoot(3).Select(p => p.RootKind));
        Assert.Empty(graph.PathsToRoot(0));
        Assert.Equal("Static", HeapGraph.RootCategory("Static field App.Cache.items"));
        Assert.Equal("Handle", HeapGraph.RootCategory("Handle (Pinning)"));
        Assert.Equal("Stack", HeapGraph.RootCategory("Stack"));
    }
}
