using System.Globalization;
using OpenDevelop.Profiler.Cpu;

namespace OpenDevelop.Profiler.Insights;

/// <summary>A function with its share of the shown weight: 1 is everything the filter accepts.</summary>
public sealed record FrameShare(string Name, string Module, double Total, double Self);

/// <summary>A step of the heaviest path. <paramref name="Repeats"/> above 1 means the function calls itself that many levels deep; the shares are those of the outermost call.</summary>
public sealed record PathFrame(string Name, string Module, double Total, double Self, int Repeats);

/// <summary>A caller with the part of the function's own cost that was reached through it: 1 is all of it.</summary>
public sealed record CallerShare(string Name, double Share);

/// <summary>
/// A function by its own cost, with its heaviest direct callers and the chain of heaviest callers above it, innermost
/// first. The chain is a single path: where <see cref="Callers"/> shows the cost is split, it is only the largest part.
/// </summary>
public sealed record HotFunction(
    string Name, string Module, double Self, double Total, IReadOnlyList<CallerShare> Callers, IReadOnlyList<string> CalledFrom);

/// <summary>A function of the user's own code with what it costs itself plus the external code it calls directly.</summary>
public sealed record ResponsibleFunction(string Name, string Module, double Own, double Total);

public sealed record ModuleShare(string Module, double Self, bool UserCode);

public sealed record ThreadShare(int ThreadId, double Share, string Entry);

/// <summary>A kind of work recognised by frame names (waiting, copying memory, ...), by the self cost it covers.</summary>
public sealed record WorkShare(string Kind, double Self, string Example);

/// <summary>A stretch of the capture: between two markers, or one of the busiest slices of the timeline.</summary>
public sealed record TimeSlice(double StartMs, double EndMs, string? Label, double Share, IReadOnlyList<FrameShare> Top);

/// <summary>What a CPU or allocation capture says, reduced to what a diagnosis starts from.</summary>
public sealed record CpuInsightsReport(
    string Capture,
    string Unit,
    double DurationMs,
    double SampleIntervalMs,
    long Samples,
    long Shown,
    string Scope,
    double ExternalShare,
    int RepairedStacks,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<PathFrame> HotPath,
    IReadOnlyList<HotFunction> TopSelf,
    IReadOnlyList<ResponsibleFunction> TopUserCode,
    IReadOnlyList<ModuleShare> Modules,
    IReadOnlyList<WorkShare> Work,
    IReadOnlyList<ThreadShare> Threads,
    IReadOnlyList<TimeSlice> Slices);

/// <summary>One function in detail: who calls it and what it calls.</summary>
public sealed record FunctionDetail(
    string Name, string Module, double Total, double Self, IReadOnlyList<FrameShare> Callers, IReadOnlyList<FrameShare> Callees);

/// <summary>
/// Reduces a profile to the facts that locate a problem: where the weight goes, through which callers, in whose code,
/// on which thread and when. The report views show the same data piece by piece; this is the whole picture in one
/// small object, for a reader that cannot look at a screen.
/// </summary>
public static class CpuInsights
{
    // Kinds of work that say more than their function names do. Matched against the method name, first hit wins.
    static readonly (string Kind, string[] Names)[] WorkKinds =
    [
        ("waiting", ["WaitHandle.Wait", "Monitor.Wait", "Monitor.Enter", "Thread.Sleep", "SemaphoreSlim.Wait", "ManualResetEventSlim.Wait", "Task.Wait", "SpinWait", "LowLevelLifoSemaphore", "WaitForSignal"]),
        ("garbage collection", ["GC.Collect", "gc_heap", "WKS::", "SVR::", "GCHeap", "RunFinalizers"]),
        ("copying memory", ["Memmove", "BulkMoveWithWriteBarrier", "Buffer.BlockCopy", "Array.Copy", "SpanHelpers.Fill", "ClearWithReferences"]),
        ("allocation", ["JIT_New", "AllocateUninitializedArray", "RhpNew", "RhNewString", "AllocateNewArray", "FastAllocateString"]),
        ("JIT and type loading", ["CompileMethod", "PreStub", "JIT_", "TypeHandle", "ClassLoader", "RuntimeTypeHandle"]),
        ("reflection", ["System.Reflection.", "RuntimeMethodInfo.Invoke", "Activator.CreateInstance"]),
        ("exceptions", ["DispatchEx", "ExceptionServices", "StackTrace..ctor", "ThrowHelper", "RhThrowEx"]),
        ("LINQ", ["System.Linq."]),
        ("string building", ["String.Concat", "StringBuilder.", "String.Format", "String.Substring", "String.Split", "String.Join"]),
        ("regular expressions", ["System.Text.RegularExpressions.", "Onigwrap", "Oniguruma"]),
        ("file and network I/O", ["FileStream.", "RandomAccess.", "SafeFileHandle", "Socket.", "NetworkStream.", "SslStream."]),
        ("locks", ["Lock.Enter", "ReaderWriterLock", "SpinLock."]),
    ];

    /// <param name="filter">What the reader is looking at: time range, thread, Just My Code. Its user-code test also decides <see cref="CpuInsightsReport.TopUserCode"/>.</param>
    /// <param name="top">How many entries each list holds at most.</param>
    public static CpuInsightsReport Build(CpuProfile profile, ProfileFilter filter, int top = 10)
    {
        top = Math.Clamp(top, 1, 200);
        var isUserCode = filter.IsUserCode ?? UserCode.NotFramework;
        // Every list except TopUserCode names real functions, so it is computed without folding external code.
        var flat = With(filter, justMyCode: false);
        var tree = profile.BuildCallTree(flat);
        double all = Math.Max(1, tree.Total);

        var functions = profile.BuildFunctions(flat);
        var bottomUp = profile.BuildBottomUpTree(flat).Children.ToDictionary(c => c.FrameId);
        var topSelf = functions
            .Where(f => f.Self > 0)
            .OrderByDescending(f => f.Self)
            .Take(top)
            .Select(f => new HotFunction(f.Name, f.Module, f.Self / all, f.Total / all, Callers(bottomUp.GetValueOrDefault(f.FrameId)), CallerChain(bottomUp.GetValueOrDefault(f.FrameId))))
            .ToList();

        var modules = functions
            .Where(f => f.Self > 0)
            .GroupBy(f => f.Module)
            .Select(g => new ModuleShare(g.Key.Length == 0 ? "(unknown)" : g.Key, g.Sum(f => f.Self) / all, g.Any(f => f.FrameId >= 0 && isUserCode(profile.Frames[f.FrameId]))))
            .OrderByDescending(m => m.Self)
            .Take(top)
            .ToList();

        var (external, shownForExternal) = profile.ExternalCodeSelf(With(filter, justMyCode: true, isUserCode));
        var externalShare = shownForExternal == 0 ? 0 : (double)external / shownForExternal;

        var report = new CpuInsightsReport(
            Capture: profile.Unit == ProfileUnit.Kilobytes ? "allocation" : "cpu",
            Unit: profile.Unit == ProfileUnit.Kilobytes ? "share of allocated bytes" : "share of sampled thread time",
            DurationMs: profile.DurationMs,
            SampleIntervalMs: profile.SampleIntervalMs,
            Samples: profile.Samples.Count,
            Shown: profile.CountSamples(flat),
            Scope: DescribeScope(profile, filter),
            ExternalShare: externalShare,
            RepairedStacks: profile.RepairedStacks,
            Findings: [],
            HotPath: HotPath(tree, all),
            TopSelf: topSelf,
            TopUserCode: ResponsibleUserCode(profile, With(filter, justMyCode: true, isUserCode), top),
            Modules: modules,
            Work: Work(functions, all, top),
            Threads: Threads(profile, flat, top),
            Slices: Slices(profile, flat, Math.Min(top, 8)));
        return report with { Findings = Findings(profile, report) };
    }

    /// <summary>The functions whose name contains <paramref name="pattern"/> (case ignored), heaviest first, with callers and callees.</summary>
    public static IReadOnlyList<FunctionDetail> Function(CpuProfile profile, ProfileFilter filter, string pattern, int top = 10)
    {
        top = Math.Clamp(top, 1, 200);
        var flat = With(filter, justMyCode: false);
        double all = Math.Max(1, profile.BuildCallTree(flat).Total);
        return profile.BuildFunctions(flat)
            .Where(f => f.FrameId >= 0 && f.Name.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Total)
            .Take(5)
            .Select(f => profile.BuildCallerCallee(f.FrameId, flat))
            .OfType<CallerCalleeView>()
            .Select(view => new FunctionDetail(
                view.Function.Name, view.Function.Module, view.Function.Total / all, view.Function.Self / all,
                Shares(view.Callers, all, top), Shares(view.Callees, all, top)))
            .ToList();
    }

    static IReadOnlyList<FrameShare> Shares(IReadOnlyList<FunctionStat> functions, double all, int top) =>
        functions.OrderByDescending(f => f.Total).Take(top).Select(f => new FrameShare(f.Name, f.Module, f.Total / all, f.Self / all)).ToList();

    static ProfileFilter With(ProfileFilter filter, bool justMyCode, Func<FrameInfo, bool>? isUserCode = null, double? startMs = null, double? endMs = null, int? threadId = null) => new()
    {
        StartMs = startMs ?? filter.StartMs,
        EndMs = endMs ?? filter.EndMs,
        ThreadId = threadId ?? filter.ThreadId,
        IncludeExternalSamples = filter.IncludeExternalSamples,
        JustMyCode = justMyCode,
        IsUserCode = isUserCode ?? filter.IsUserCode,
    };

    // The heaviest path from the root, as far as it still carries a twentieth of everything, without the frames that
    // only pass the weight on: a frame is kept if it is the first or the last, or loses weight to a sibling or to its
    // own body. A function that calls itself is one step. A UI stack is a hundred frames deep and says the same in ten.
    static IReadOnlyList<PathFrame> HotPath(CallTreeNode root, double all)
    {
        var path = root.HotPath(0.5).TakeWhile(node => node.Total >= all * 0.05).ToList();
        var kept = new List<PathFrame>();
        for (var i = 0; i < path.Count; i++)
        {
            var node = path[i];
            if (kept.Count > 0 && kept[^1].Name == node.Name && path[i - 1].Name == node.Name)
            {
                kept[^1] = kept[^1] with { Repeats = kept[^1].Repeats + 1 };
                continue;
            }
            var passesOn = i + 1 < path.Count && path[i + 1].Total >= node.Total * 0.98 && path[i + 1].Name != node.Name;
            if (i == 0 || i == path.Count - 1 || !passesOn)
                kept.Add(new PathFrame(node.Name, node.Module, node.Total / all, node.Self / all, 1));
        }
        return kept;
    }

    // In the bottom-up tree the children of a function are its callers, weighted by the function's own cost.
    static IReadOnlyList<CallerShare> Callers(CallTreeNode? leaf) =>
        leaf is null || leaf.Total == 0
            ? []
            : leaf.Children.Take(3).Select(caller => new CallerShare(caller.Name, (double)caller.Total / leaf.Total)).ToList();

    static IReadOnlyList<string> CallerChain(CallTreeNode? leaf)
    {
        var chain = new List<string>();
        for (var node = leaf; node is { Children.Count: > 0 } && chain.Count < 6; node = node.Children[0])
            chain.Add(node.Children[0].Name);
        return chain;
    }

    // With external code folded, a user function's own cost is its body plus what the external code it calls directly
    // costs in itself (the folded node's own weight, not the user code that external code calls back into): the answer
    // to "which of my functions should I look at".
    static IReadOnlyList<ResponsibleFunction> ResponsibleUserCode(CpuProfile profile, ProfileFilter justMyCode, int top)
    {
        var tree = profile.BuildCallTree(justMyCode);
        double all = Math.Max(1, tree.Total);
        var own = new Dictionary<int, long>();
        var pending = new Stack<CallTreeNode>(tree.Children);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node.FrameId >= 0)
            {
                var cost = node.Self;
                foreach (var child in node.Children)
                    if (child.FrameId == CallTreeNode.ExternalCodeFrameId)
                        cost += child.Self;
                own[node.FrameId] = own.GetValueOrDefault(node.FrameId) + cost;
            }
            foreach (var child in node.Children)
                pending.Push(child);
        }
        var totals = profile.BuildFunctions(justMyCode).Where(f => f.FrameId >= 0).ToDictionary(f => f.FrameId, f => f.Total);
        return own
            .Where(entry => entry.Value > 0)
            .OrderByDescending(entry => entry.Value)
            .Take(top)
            .Select(entry => new ResponsibleFunction(
                profile.NameOf(entry.Key), profile.ModuleOf(entry.Key), entry.Value / all, totals.GetValueOrDefault(entry.Key) / all))
            .ToList();
    }

    static IReadOnlyList<WorkShare> Work(IReadOnlyList<FunctionStat> functions, double all, int top)
    {
        var byKind = new Dictionary<string, (long Self, FunctionStat Heaviest)>();
        foreach (var function in functions)
        {
            if (function.Self <= 0 || KindOf(function.Name) is not { } kind)
                continue;
            var known = byKind.GetValueOrDefault(kind);
            byKind[kind] = (known.Self + function.Self, known.Heaviest is null || function.Self > known.Heaviest.Self ? function : known.Heaviest);
        }
        return byKind
            .Select(entry => new WorkShare(entry.Key, entry.Value.Self / all, entry.Value.Heaviest.Name))
            .Where(work => work.Self >= 0.01)
            .OrderByDescending(work => work.Self)
            .Take(top)
            .ToList();
    }

    internal static string? KindOf(string functionName)
    {
        foreach (var (kind, names) in WorkKinds)
            foreach (var name in names)
                if (functionName.Contains(name, StringComparison.Ordinal))
                    return kind;
        return null;
    }

    static IReadOnlyList<ThreadShare> Threads(CpuProfile profile, ProfileFilter filter, int top)
    {
        var counts = new Dictionary<int, long>();
        var entries = new Dictionary<int, string>();
        long all = 0;
        foreach (var sample in profile.Samples)
        {
            if (!filter.Accepts(sample))
                continue;
            all++;
            counts[sample.ThreadId] = counts.GetValueOrDefault(sample.ThreadId) + 1;
            if (!entries.ContainsKey(sample.ThreadId) && sample.Stack.Length > 0)
                entries[sample.ThreadId] = profile.NameOf(sample.Stack[0]);
        }
        return counts
            .OrderByDescending(entry => entry.Value)
            .Take(top)
            .Select(entry => new ThreadShare(entry.Key, (double)entry.Value / Math.Max(1, all), entries.GetValueOrDefault(entry.Key, string.Empty)))
            .ToList();
    }

    // With markers the capture is cut at them, which is how the person recording it divided it. Without, the busiest
    // tenths of the range are listed, so a burst is not averaged away.
    static IReadOnlyList<TimeSlice> Slices(CpuProfile profile, ProfileFilter filter, int top)
    {
        var start = Math.Max(0, filter.StartMs);
        var end = Math.Min(profile.DurationMs, filter.EndMs);
        if (end <= start)
            return [];
        double all = Math.Max(1, profile.CountSamples(filter));
        var cuts = new List<(double At, string? Label)> { (start, null) };
        foreach (var marker in profile.Markers)
            if (marker.TimeMs > start && marker.TimeMs < end)
                cuts.Add((marker.TimeMs, marker.Label));
        var slices = new List<TimeSlice>();
        if (cuts.Count > 1)
        {
            for (var i = 0; i < cuts.Count; i++)
                slices.Add(Slice(cuts[i].At, i + 1 < cuts.Count ? cuts[i + 1].At : end, cuts[i].Label is { } label ? "from marker: " + label : "before the first marker"));
            return slices.Take(top + 1).ToList();
        }

        const int parts = 10;
        var width = (end - start) / parts;
        for (var i = 0; i < parts; i++)
            slices.Add(Slice(start + i * width, i == parts - 1 ? end : start + (i + 1) * width, null));
        // Report a burst only: slices that hold clearly more than an even share.
        return slices.Where(s => s.Share >= 1.5 / parts).OrderByDescending(s => s.Share).Take(3).OrderBy(s => s.StartMs).ToList();

        TimeSlice Slice(double from, double to, string? label)
        {
            var range = With(filter, justMyCode: false, startMs: from, endMs: to);
            double shown = profile.CountSamples(range);
            var topFunctions = shown == 0
                ? []
                : profile.BuildFunctions(range).Where(f => f.Self > 0).OrderByDescending(f => f.Self).Take(3)
                    .Select(f => new FrameShare(f.Name, f.Module, f.Total / shown, f.Self / shown)).ToList();
            return new TimeSlice(from, to, label, shown / all, topFunctions);
        }
    }

    static string DescribeScope(CpuProfile profile, ProfileFilter filter)
    {
        var parts = new List<string>();
        parts.Add(double.IsInfinity(filter.StartMs) && double.IsInfinity(filter.EndMs)
            ? "whole capture"
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, filter.StartMs):0} ms to {Math.Min(profile.DurationMs, filter.EndMs):0} ms"));
        parts.Add(filter.ThreadId is { } thread ? "thread " + thread.ToString(CultureInfo.InvariantCulture) : "all threads");
        parts.Add(filter.IncludeExternalSamples ? "running and blocked samples" : "running samples only");
        return string.Join(", ", parts);
    }

    static IReadOnlyList<Finding> Findings(CpuProfile profile, CpuInsightsReport report)
    {
        var findings = new List<Finding>();
        if (report.Shown < 200)
            findings.Add(new("few-samples", $"Only {report.Shown} samples are in scope: shares below a few percent are noise. Record longer or widen the range."));
        if (report.TopSelf is [var hottest, ..] && hottest.Self >= 0.2)
            findings.Add(new("hot-function", $"{hottest.Name} alone takes {Percent(hottest.Self)} in its own body" +
                (hottest.Callers is [var caller, ..] ? $"; {Percent(caller.Share)} of that is reached through {caller.Name}." : ".")));
        if (report.TopUserCode is [var responsible, ..] && responsible.Own >= 0.1)
            findings.Add(new("user-code", $"In your own code, {responsible.Name} accounts for {Percent(responsible.Own)} (its body and the framework calls it makes directly)."));
        if (report.ExternalShare >= 0.5)
            findings.Add(new("external-code", $"{Percent(report.ExternalShare)} is spent in code that is not yours: read TopSelf and Modules for where, and TopUserCode for which of your calls lead there."));
        foreach (var work in report.Work.Where(w => w.Self >= 0.1))
            findings.Add(new("work:" + work.Kind, $"{Percent(work.Self)} is {work.Kind} (for example {work.Example})."));
        if (report.Threads is [var busiest, _, ..] && busiest.Share >= 0.8)
            findings.Add(new("one-thread", $"Thread {busiest.ThreadId} ({busiest.Entry}) has {Percent(busiest.Share)} of the samples: the work is not spread over threads."));
        if (report.Slices.Count > 0 && report.Slices.All(s => s.Label is null))
            findings.Add(new("burst", "The load is uneven: " + string.Join("; ", report.Slices.Select(s =>
                string.Create(CultureInfo.InvariantCulture, $"{s.StartMs:0}-{s.EndMs:0} ms holds {Percent(s.Share)}"))) + "."));
        if (profile.RepairedStacks > 0)
            findings.Add(new("deep-stacks", $"{profile.RepairedStacks} stacks were deeper than the sampler records (about 100 frames), a sign of deep recursion; their outer frames were put back from the thread's usual call chain."));
        if (profile.Unit == ProfileUnit.Kilobytes)
            findings.Add(new("allocation-capture", "Shares are of allocated bytes, not of time: a high share means much garbage, not necessarily slow code."));
        return findings;
    }

    static string Percent(double share) => (share * 100).ToString(share < 0.1 ? "0.#" : "0", CultureInfo.InvariantCulture) + "%";
}
