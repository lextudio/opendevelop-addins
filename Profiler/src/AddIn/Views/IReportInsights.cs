namespace OpenDevelop.Profiler.AddIn.Views;

/// <summary>
/// The data side of a report view: what the view shows, reduced to the facts a diagnosis starts from, as an object
/// that serializes to a small JSON document. A person reads the lists and charts; an assistant driving the IDE, or
/// one a person pastes the copied summary to, reads this. It follows the view: the selected time range, thread and
/// comparison are what it describes.
/// </summary>
interface IReportInsights
{
	/// <summary>
	/// Reads what the view is set to (on the UI thread) and returns the work that computes the summary, which may run
	/// on any thread: a heap's root searches take seconds.
	/// </summary>
	/// <param name="top">How many entries each list holds at most.</param>
	Func<object> PrepareInsights(int top);

	/// <summary>The same for one function (CPU, allocation) or type (heap), found by a part of its name; the work returns null if nothing matches.</summary>
	Func<object?> PrepareInsightsDetail(string name, int top);
}

static class ReportInsightsText
{
	static readonly System.Text.Json.JsonSerializerOptions Json = new()
	{
		WriteIndented = true,
		PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
		Converters = { new RoundedDouble() },
	};

	/// <summary>Computes a view's summary off the UI thread and puts it on the clipboard.</summary>
	public static async Task CopyAsync(IReportInsights view)
	{
		var compute = view.PrepareInsights(10);
		System.Windows.Clipboard.SetText(await Task.Run(() => Serialize(compute())));
	}

	/// <summary>The summary as text to paste. Numbers are rounded: nobody needs sixteen digits of a share.</summary>
	public static string Serialize(object insights) => System.Text.Json.JsonSerializer.Serialize(insights, Json);

	sealed class RoundedDouble : System.Text.Json.Serialization.JsonConverter<double>
	{
		public override double Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
			reader.GetDouble();

		// Four decimals keep a hundredth of a percent of a share and a tenth of a microsecond of a time in milliseconds.
		public override void Write(System.Text.Json.Utf8JsonWriter writer, double value, System.Text.Json.JsonSerializerOptions options) =>
			writer.WriteNumberValue(double.IsFinite(value) ? Math.Round(value, 4) : 0);
	}
}
