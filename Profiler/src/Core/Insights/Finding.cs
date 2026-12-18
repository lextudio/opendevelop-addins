namespace OpenDevelop.Profiler.Insights;

/// <summary>
/// One observation about a capture, in a sentence a person or an assistant can act on. <paramref name="Kind"/> is a
/// stable word to match on (for example <c>external-code</c>); the text carries the numbers.
/// </summary>
public sealed record Finding(string Kind, string Text);
