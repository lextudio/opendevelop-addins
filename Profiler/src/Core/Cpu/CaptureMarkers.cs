using System.Text.Json;

namespace OpenDevelop.Profiler.Cpu;

/// <summary>A named moment of a capture, in milliseconds from the first sample.</summary>
public sealed record ProfileMarker(double TimeMs, string Label);

/// <summary>
/// Moments the user (or a script driving the target) marked while a capture was recording, kept in
/// <c>markers.json</c> beside the capture file with their wall-clock time, so the report can show where on the
/// timeline each one fell.
/// </summary>
public static class CaptureMarkers
{
    public const string FileName = "markers.json";

    sealed record Stored(DateTime Utc, string Label);

    static readonly object Sync = new();

    /// <summary>Adds a marker for a capture whose file is in <paramref name="directory"/>.</summary>
    public static void Add(string directory, string label, DateTime utc)
    {
        lock (Sync)
        {
            var path = Path.Combine(directory, FileName);
            var all = ReadStored(path);
            all.Add(new Stored(utc.ToUniversalTime(), label));
            File.WriteAllText(path, JsonSerializer.Serialize(all));
        }
    }

    /// <summary>
    /// The markers beside a capture file, on the profile's clock. <paramref name="sessionStartUtc"/> is when the
    /// capture session began and <paramref name="originMs"/> how long after that the first sample was taken. Markers
    /// outside the samples are dropped. A missing or unreadable file gives none.
    /// </summary>
    public static IReadOnlyList<ProfileMarker> Load(string capturePath, DateTime sessionStartUtc, double originMs, double durationMs)
    {
        var directory = Path.GetDirectoryName(capturePath);
        if (string.IsNullOrEmpty(directory))
            return [];
        List<Stored> stored;
        lock (Sync)
            stored = ReadStored(Path.Combine(directory, FileName));
        return stored
            .Select(m => new ProfileMarker((m.Utc - sessionStartUtc).TotalMilliseconds - originMs, m.Label))
            .Where(m => m.TimeMs >= 0 && m.TimeMs <= durationMs)
            .OrderBy(m => m.TimeMs)
            .ToList();
    }

    static List<Stored> ReadStored(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<Stored>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
