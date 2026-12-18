namespace OpenDevelop.Profiler.Cpu;

/// <summary>
/// Puts stacks the sampler cut off back where they belong. The runtime records a limited number of frames per sample
/// and drops the outermost ones of a deeper stack, so such a sample starts in the middle of a call chain and would
/// show up as a root of its own beside the thread's entry point.
/// </summary>
public static class TruncatedStacks
{
    /// <summary>The frame put above a cut-off stack whose missing callers are not known.</summary>
    public const string FrameName = "[Truncated Stack]";

    /// <summary>Stacks shorter than this are never taken for cut off, whatever the deepest stack of a capture is.</summary>
    public const int MinimumLimit = 64;

    /// <summary>
    /// Repairs the samples in place and returns how many were changed. A stack counts as cut off when it is as deep as
    /// the deepest stack of the capture and does not start with the frame its thread's stacks usually start with. If
    /// its first frame lies on the chain most of the thread's samples share, the frames above it on that chain are put
    /// back; otherwise it is hung below the thread's entry frame under <see cref="FrameName"/>.
    /// </summary>
    public static int Repair(List<FrameInfo> frames, List<CpuSample> samples)
    {
        var limit = 0;
        foreach (var sample in samples)
            limit = Math.Max(limit, sample.Stack.Length);
        if (limit < MinimumLimit)
            return 0;

        var chains = new Dictionary<int, int[]>();
        foreach (var thread in samples.Where(s => s.Stack.Length > 0 && s.Stack.Length < limit).GroupBy(s => s.ThreadId))
            chains[thread.Key] = CommonChain(thread.Select(s => s.Stack).ToList());

        var marker = -1;
        var repaired = 0;
        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            var stack = sample.Stack;
            if (stack.Length < limit || !chains.TryGetValue(sample.ThreadId, out var chain) || chain.Length == 0 || stack[0] == chain[0])
                continue;

            int[] whole;
            var at = Array.IndexOf(chain, stack[0]);
            if (at > 0)
            {
                whole = new int[at + stack.Length];
                Array.Copy(chain, whole, at);
                Array.Copy(stack, 0, whole, at, stack.Length);
            }
            else
            {
                if (marker < 0)
                {
                    marker = frames.Count;
                    frames.Add(new FrameInfo(FrameName, string.Empty));
                }
                whole = new int[stack.Length + 2];
                whole[0] = chain[0];
                whole[1] = marker;
                Array.Copy(stack, 0, whole, 2, stack.Length);
            }
            samples[i] = new CpuSample(sample.TimeMs, sample.ThreadId, sample.State, whole);
            repaired++;
        }
        return repaired;
    }

    // The frames most of a thread's complete stacks start with: at each depth the frame that more than half of the
    // stacks still following the chain have there.
    static int[] CommonChain(List<int[]> stacks)
    {
        var chain = new List<int>();
        var following = stacks;
        for (var depth = 0; following.Count > 0; depth++)
        {
            var counts = new Dictionary<int, int>();
            foreach (var stack in following)
                if (stack.Length > depth)
                    counts[stack[depth]] = counts.GetValueOrDefault(stack[depth]) + 1;
            if (counts.Count == 0)
                break;
            var best = counts.MaxBy(pair => pair.Value);
            if (best.Value * 2 <= following.Count)
                break;
            chain.Add(best.Key);
            following = following.Where(stack => stack.Length > depth && stack[depth] == best.Key).ToList();
        }
        return chain.ToArray();
    }
}
