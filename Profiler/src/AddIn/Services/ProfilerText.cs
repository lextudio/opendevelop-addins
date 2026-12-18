using ICSharpCode.Core;

namespace OpenDevelop.Profiler.AddIn.Services;

/// <summary>
/// A string of the Profiler from the host's resources, or the English text given here when the host does not have it.
/// The Profiler's strings live in the host, so an add-in newer than the host it is loaded in (OpenDevelop 6.0.0) asks
/// for names that host has never heard of; an unknown resource comes back as its own key.
/// </summary>
static class ProfilerText
{
	public static string Get(string key, string english)
	{
		var text = StringParser.Parse("${res:AddIns.Profiler." + key + "}");
		return text.Contains("AddIns.Profiler.", StringComparison.Ordinal) ? english : text;
	}

	public static string Format(string key, string english, params object[] arguments) =>
		string.Format(System.Globalization.CultureInfo.CurrentCulture, Get(key, english), arguments);
}
