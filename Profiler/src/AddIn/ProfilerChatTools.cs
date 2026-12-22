using System.Text;
using System.Text.Json;
using OpenDevelop.Extensibility;
using OpenDevelop.Profiler;
using OpenDevelop.Profiler.Cpu;
using OpenDevelop.Profiler.Insights;

namespace OpenDevelop.Profiler.AddIn;

// The Chat add-in's contract for the coding agents' tools, service OpenDevelop.Chat.Tools 1.0 (its README, "Tools of other
// add-ins"). This add-in has its own copy, as it has none of Chat's assemblies.
public sealed record ChatTool(string Name, string Description, string InputSchema);

public sealed record ChatToolResult(string Text, bool IsError = false);

public interface IChatToolSource
{
	Task<string?> GetInstructionsAsync(CancellationToken cancellationToken);
	Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken);
	Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken);
}

/// <summary>
/// Lets the coding agents in the Chat window read the Profiler's analysis of a capture or a dump: the same insights its report
/// view shows, as JSON.
/// </summary>
public sealed class ProfilerChatTools : IChatToolSource
{
	[Contribution]
	public static BrokeredServiceConfiguration Configuration { get; } =
		new("OpenDevelop.Chat.Tools", new Version(1, 0), typeof(IChatToolSource), typeof(ProfilerChatTools));

	const string PathArgument = """{"type":"object","properties":{"path":{"type":"string","description":"The capture (.nettrace) or dump file."}},"required":["path"]}""";
	const string FunctionArguments = """{"type":"object","properties":{"path":{"type":"string","description":"The CPU capture (.nettrace)."},"function":{"type":"string","description":"Part of the function's name."}},"required":["path","function"]}""";

	static readonly JsonSerializerOptions options = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

	public async Task<string?> GetInstructionsAsync(CancellationToken cancellationToken)
	{
		var open = System.Windows.Application.Current is { } application
			? await application.Dispatcher.InvokeAsync(Views.ProfilerReportControl.ShownReports, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).Task.ConfigureAwait(false)
			: Array.Empty<string>();
		var text = new StringBuilder("The Profiler records CPU samples, allocations and heaps of .NET processes into .nettrace captures, and opens memory dumps. ")
			.Append("Its tools 'capture_insights' and 'function_detail' read a capture as its report does; prefer them to reading the file yourself.");
		if (open.Count > 0)
			text.Append(" Reports open now: ").Append(string.Join(", ", open.Select(path => "'" + path + "'")))
				.Append(open.Count == 1 ? "; \"this capture\" or \"this dump\" means it." : "; the last one was opened most recently.");
		return text.ToString();
	}

	public Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken)
		=> Task.FromResult<IReadOnlyList<ChatTool>>(new[] {
			new ChatTool("capture_insights", "Analyses a CPU or allocation capture, a heap capture or a memory dump: findings, hot path, top functions, modules and threads (CPU); largest and growing types (heap); threads, exceptions and largest objects (dump).", PathArgument),
			new ChatTool("function_detail", "For a function of a CPU capture: its share, who calls it and what it calls.", FunctionArguments),
		});

	public Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken)
		=> Task.Run(() => {
			try {
				using var document = JsonDocument.Parse(arguments);
				string? path = Text(document.RootElement, "path");
				if (path == null || !File.Exists(path))
					return new ChatToolResult("No such file: " + path, true);
				var report = ReportLoader.Load(path);
				switch (name) {
					case "capture_insights":
						if (report.Cpu != null)
							return Json(CpuInsights.Build(report.Cpu, ProfileFilter.Default));
						if (report.Heap != null)
							return Json(HeapInsights.Build(report.Heap));
						if (report.Dump != null)
							return Json(HeapInsights.Build(report.Dump));
						return new ChatToolResult("The file holds nothing the Profiler can analyse.", true);
					case "function_detail":
						if (report.Cpu == null)
							return new ChatToolResult("Only a CPU or allocation capture has functions.", true);
						return Text(document.RootElement, "function") is { Length: > 0 } function
							? Json(CpuInsights.Function(report.Cpu, ProfileFilter.Default, function))
							: new ChatToolResult("The argument 'function' is required.", true);
					default:
						return new ChatToolResult("There is no tool " + name + ".", true);
				}
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				return new ChatToolResult(ex.Message, true);
			}
		}, cancellationToken);

	static string? Text(JsonElement arguments, string name)
		=> arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	static ChatToolResult Json<T>(T value) => new(JsonSerializer.Serialize(value, options));
}
