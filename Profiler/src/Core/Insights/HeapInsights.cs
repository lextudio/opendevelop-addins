using System.Globalization;
using OpenDevelop.Profiler.Dump;
using OpenDevelop.Profiler.Heap;

namespace OpenDevelop.Profiler.Insights;

/// <summary>A type on the heap. Differences are to the snapshot compared with, and zero without one.</summary>
public sealed record HeapTypeInsight(
    string Name,
    long Count,
    long Size,
    long CountDiff,
    long SizeDiff,
    long? RetainedSize,
    IReadOnlyList<SizeClass> SizeClasses,
    IReadOnlyList<string> KeptAliveBy,
    IReadOnlyList<TypeLink> ReferencedBy);

public sealed record HeapInsightsReport(
    long Objects,
    long Bytes,
    long? ObjectsDiff,
    long? BytesDiff,
    bool HasReferences,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<HeapTypeInsight> Largest,
    IReadOnlyList<HeapTypeInsight> Grown,
    IReadOnlyList<HeapObjectInsight> LargestRetainers,
    IReadOnlyList<DelegateTarget> DelegateTargets,
    IReadOnlyList<DuplicateString> DuplicateStrings,
    IReadOnlyList<SparseArray> SparseArrays);

public sealed record HeapObjectInsight(string Type, string Address, long Size, long RetainedSize);

/// <summary>Threads of a process dump that share a top frame, and those that carry an exception.</summary>
public sealed record DumpInsightsReport(
    string Runtime,
    int Threads,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<DumpThreadGroup> ThreadsByTopFrame,
    IReadOnlyList<DumpThreadInsight> Exceptions,
    HeapInsightsReport Heap);

public sealed record DumpThreadGroup(string TopFrame, int Threads, IReadOnlyList<string> Stack);

public sealed record DumpThreadInsight(int ManagedId, string Exception, IReadOnlyList<string> Stack);

/// <summary>
/// Reduces a heap snapshot to what a memory question starts from: what is big, what grew, what keeps it alive.
/// </summary>
public static class HeapInsights
{
    /// <param name="detailed">How many of the listed types get size classes, root paths and referrers (each costs a search of the graph).</param>
    public static HeapInsightsReport Build(HeapSnapshot snapshot, HeapSnapshot? baseline = null, ContentInsights? contents = null, int top = 10, int detailed = 5)
    {
        top = Math.Clamp(top, 1, 200);
        var graph = snapshot.Graph;
        var retained = graph?.RetainedByType().ToDictionary(t => t.TypeName, t => t.RetainedSize);
        var diffs = baseline is null ? null : snapshot.Compare(baseline).ToDictionary(d => d.Name);

        var largest = snapshot.Types
            .OrderByDescending(t => retained?.GetValueOrDefault(t.Name) ?? t.Size)
            .ThenByDescending(t => t.Size)
            .Take(top)
            .Select((t, index) => Describe(t.Name, t.Count, t.Size, index < detailed))
            .ToList();
        var grown = diffs is null
            ? []
            : diffs.Values
                .Where(d => d.SizeDiff > 0)
                .OrderByDescending(d => d.SizeDiff)
                .Take(top)
                .Select((d, index) => Describe(d.Name, d.Count, d.Size, index < detailed))
                .ToList();

        var report = new HeapInsightsReport(
            Objects: snapshot.ObjectCount,
            Bytes: snapshot.HeapSize,
            ObjectsDiff: baseline is null ? null : snapshot.ObjectCount - baseline.ObjectCount,
            BytesDiff: baseline is null ? null : snapshot.HeapSize - baseline.HeapSize,
            HasReferences: graph is not null,
            Findings: [],
            Largest: largest,
            Grown: grown,
            LargestRetainers: graph?.LargestRetainers(top)
                .Select(o => new HeapObjectInsight(o.TypeName, "0x" + o.Instance.Address.ToString("x", CultureInfo.InvariantCulture), o.Instance.Size, o.Instance.RetainedSize))
                .ToList() ?? [],
            DelegateTargets: graph?.DelegateTargets(top) ?? [],
            DuplicateStrings: contents?.DuplicateStrings.OrderByDescending(s => s.WastedBytes).Take(top).ToList() ?? [],
            SparseArrays: contents?.SparseArrays.OrderByDescending(a => a.WastedBytes).Take(top).ToList() ?? []);
        return report with { Findings = Findings(report, contents) };

        HeapTypeInsight Describe(string name, long count, long size, bool withDetail)
        {
            var diff = diffs?.GetValueOrDefault(name);
            var detail = withDetail && graph is not null;
            return new HeapTypeInsight(
                name, count, size, diff?.CountDiff ?? 0, diff?.SizeDiff ?? 0,
                retained is null ? null : retained.GetValueOrDefault(name),
                detail ? graph!.SizeClasses(name) : [],
                detail ? graph!.PathsToRoot(name).Select(Format).ToList() : [],
                detail ? graph!.ReferencedBy(name).Take(5).ToList() : []);
        }
    }

    /// <summary>One type in detail, by exact name or, failing that, the largest type whose name contains the text.</summary>
    public static HeapTypeInsight? Type(HeapSnapshot snapshot, HeapSnapshot? baseline, string name)
    {
        var type = snapshot.Types.FirstOrDefault(t => t.Name == name)
            ?? snapshot.Types.Where(t => t.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(t => t.Size).FirstOrDefault();
        if (type is null)
            return null;
        var graph = snapshot.Graph;
        var before = baseline?.Types.FirstOrDefault(t => t.Name == type.Name);
        return new HeapTypeInsight(
            type.Name, type.Count, type.Size,
            baseline is null ? 0 : type.Count - (before?.Count ?? 0),
            baseline is null ? 0 : type.Size - (before?.Size ?? 0),
            graph?.RetainedByType().FirstOrDefault(t => t.TypeName == type.Name)?.RetainedSize,
            graph?.SizeClasses(type.Name) ?? [],
            graph?.PathsToRoot(type.Name).Select(Format).ToList() ?? [],
            graph?.ReferencedBy(type.Name).Take(20).ToList() ?? []);
    }

    public static DumpInsightsReport Build(DumpReport dump, int top = 10)
    {
        top = Math.Clamp(top, 1, 200);
        var groups = dump.Threads
            .Where(t => t.Frames.Count > 0)
            .GroupBy(t => t.Frames[0])
            .OrderByDescending(g => g.Count())
            .Take(top)
            .Select(g => new DumpThreadGroup(g.Key, g.Count(), g.First().Frames.Take(12).ToList()))
            .ToList();
        var exceptions = dump.Threads
            .Where(t => !string.IsNullOrEmpty(t.Exception))
            .Take(top)
            .Select(t => new DumpThreadInsight(t.ManagedId, t.Exception!, t.Frames.Take(12).ToList()))
            .ToList();
        var findings = new List<Finding>();
        foreach (var thread in exceptions)
            findings.Add(new("exception", $"Thread {thread.ManagedId} carries {thread.Exception}" + (thread.Stack.Count > 0 ? $" at {thread.Stack[0]}." : ".")));
        foreach (var group in groups.Where(g => g.Threads >= 4 && CpuInsights.KindOf(g.TopFrame) is "waiting" or "locks"))
            findings.Add(new("blocked-threads", $"{group.Threads} threads are stopped in {group.TopFrame}: look at the lock or event they wait for."));
        return new DumpInsightsReport(
            dump.Info.RuntimeVersion, dump.Threads.Count, findings, groups, exceptions, Build(dump.Heap, null, dump.Contents, top));
    }

    static string Format(HeapPath path) => path.RootKind + " -> " + string.Join(" -> ", path.Types);

    static IReadOnlyList<Finding> Findings(HeapInsightsReport report, ContentInsights? contents)
    {
        var findings = new List<Finding>();
        if (!report.HasReferences)
            findings.Add(new("no-references", "This snapshot has type totals only: nothing can be said about what keeps objects alive."));
        if (report.BytesDiff is { } bytesDiff)
            findings.Add(new("heap-change", $"The heap changed by {Bytes(bytesDiff)} and {report.ObjectsDiff:+#,0;-#,0;0} objects against the compared snapshot."));
        foreach (var type in report.Grown.Take(3))
            findings.Add(new("grown-type", $"{type.Name} grew by {Bytes(type.SizeDiff)} ({type.CountDiff:+#,0;-#,0;0} objects)" +
                (type.KeptAliveBy.Count > 0 ? $"; kept alive by {type.KeptAliveBy[0]}." : ".")));
        if (report.Largest is [var largest, ..] && report.Bytes > 0)
        {
            var weight = largest.RetainedSize ?? largest.Size;
            findings.Add(new("largest-type", $"{largest.Name} {(largest.RetainedSize is null ? "holds" : "keeps alive")} {Bytes(weight)} of {Bytes(report.Bytes)}" +
                (largest.KeptAliveBy.Count > 0 ? $"; one path to a root: {largest.KeptAliveBy[0]}." : ".")));
        }
        foreach (var type in report.Largest.Concat(report.Grown))
        {
            var big = type.SizeClasses.Where(c => c.MinSize >= 1_000_000).ToList();
            if (big.Count > 0 && findings.All(f => f.Kind != "large-objects:" + type.Name))
                findings.Add(new("large-objects:" + type.Name, $"{type.Name} has {big.Sum(c => c.Count)} objects of 1 MB or more, {Bytes(big.Sum(c => c.Bytes))} together: these live on the large object heap."));
        }
        if (report.LargestRetainers is [var retainer, ..] && report.Bytes > 0 && retainer.RetainedSize >= report.Bytes / 10)
            findings.Add(new("largest-retainer", $"One {retainer.Type} object ({retainer.Address}) keeps {Bytes(retainer.RetainedSize)} alive by itself: freeing it frees that much."));
        // Many delegates on objects that keep nothing alive are ordinary (static lambdas, menu commands).
        if (report.DelegateTargets.FirstOrDefault(t => t.Delegates >= 100 && t.RetainedSize >= 1_000_000) is { } target)
            findings.Add(new("event-handlers", $"{target.Delegates:#,0} delegates point at {target.TypeName} objects ({Bytes(target.RetainedSize)} kept alive): check for event handlers that are never removed."));
        if (contents is not null && contents.TotalWastedByDuplicateStrings >= 1_000_000)
            findings.Add(new("duplicate-strings", $"Duplicate strings waste {Bytes(contents.TotalWastedByDuplicateStrings)}."));
        if (contents is not null && contents.TotalWastedBySparseArrays >= 1_000_000)
            findings.Add(new("sparse-arrays", $"Mostly empty arrays waste {Bytes(contents.TotalWastedBySparseArrays)}."));
        return findings;
    }

    static string Bytes(long bytes)
    {
        var sign = bytes < 0 ? "-" : string.Empty;
        double value = Math.Abs((double)bytes);
        return sign + (value >= 1_000_000 ? (value / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + " MB"
            : value >= 1_000 ? (value / 1_000).ToString("0.#", CultureInfo.InvariantCulture) + " kB"
            : value.ToString("0", CultureInfo.InvariantCulture) + " B");
    }
}
