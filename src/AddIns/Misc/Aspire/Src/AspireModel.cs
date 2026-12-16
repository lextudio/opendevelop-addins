using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ICSharpCode.CloudTools;

namespace ICSharpCode.Aspire
{
	/// <summary>A tool call failed, or the add-in cannot do what was asked. The message is shown to the user.</summary>
	public sealed class AspireException : CliException
	{
		public AspireException(string message) : base(message) { }
	}

	/// <summary>A running AppHost. <see cref="DashboardUrl"/> carries a login token: it is opened, never shown or logged.</summary>
	public sealed record RunningAppHost(string Path, int ProcessId, string? DashboardUrl)
	{
		public override string ToString() => $"{Path} ({ProcessId})";
	}

	/// <summary>One resource of a running AppHost, with only the fields the window uses.</summary>
	public sealed record AspireResource(string Name, string DisplayName, string Type, string State, string Health, int? ExitCode,
		IReadOnlyList<string> Urls, int? ProcessId, string? ProjectPath, IReadOnlyList<string> Commands)
	{
		/// <summary>The build step and other helpers Aspire adds for itself.</summary>
		public bool IsInternal => DisplayName.StartsWith("__", StringComparison.Ordinal);
		public bool IsRunning => State == "Running";
		/// <summary>A .NET project whose own process is known, so that the debugger can attach to it.</summary>
		public bool CanAttach => IsRunning && ProcessId > 0 && ProjectPath != null;
		public bool Has(string command) => Commands.Contains(command);
	}

	/// <summary>
	/// Reads the JSON of the Aspire CLI. <c>aspire describe</c> also prints every environment variable of every resource, secrets
	/// included, so this reads named fields only, and no message here quotes the text it was given.
	/// </summary>
	public static class AspireJson
	{
		/// <summary>The array <c>aspire ps --format Json</c> prints.</summary>
		public static IReadOnlyList<RunningAppHost> ReadAppHosts(string json)
		{
			using var document = Parse(json, "aspire ps");
			if (document == null || document.RootElement.ValueKind != JsonValueKind.Array)
				return Array.Empty<RunningAppHost>();
			var hosts = new List<RunningAppHost>();
			foreach (var e in document.RootElement.EnumerateArray())
				if (JsonRead.String(JsonRead.Get(e, "appHostPath")) is { } path)
					hosts.Add(new RunningAppHost(path, Number(JsonRead.Get(e, "appHostPid")) ?? 0, JsonRead.String(JsonRead.Get(e, "dashboardUrl"))));
			return hosts;
		}

		/// <summary>One line of <c>aspire describe --follow --format Json</c>; null for a line that is not a resource.</summary>
		public static AspireResource? ReadResource(string line)
		{
			using var document = Parse(line, "aspire describe");
			if (document == null || JsonRead.String(JsonRead.Get(document.RootElement, "name")) is not { } name)
				return null;
			var e = document.RootElement;
			var properties = JsonRead.Get(e, "properties");
			return new AspireResource(name,
				JsonRead.String(JsonRead.Get(e, "displayName")) ?? name,
				JsonRead.String(JsonRead.Get(e, "resourceTypeDisplayName")) ?? JsonRead.String(JsonRead.Get(e, "resourceType")) ?? "",
				JsonRead.String(JsonRead.Get(e, "state")) ?? "",
				JsonRead.String(JsonRead.Get(e, "healthStatus")) ?? "",
				Number(JsonRead.Get(e, "exitCode")),
				ReadUrls(JsonRead.Get(e, "urls")),
				Number(JsonRead.Get(properties, "executable.pid")),
				JsonRead.String(JsonRead.Get(properties, "project.path")),
				ReadCommands(JsonRead.Get(e, "commands")));
		}

		/// <summary>The failed and doubtful checks of <c>aspire doctor --format Json</c>, each with its advice.</summary>
		public static IReadOnlyList<string> ReadDoctorProblems(string json)
		{
			using var document = Parse(json, "aspire doctor");
			if (document == null || JsonRead.Get(document.RootElement, "checks") is not { ValueKind: JsonValueKind.Array } checks)
				return Array.Empty<string>();
			var problems = new List<string>();
			foreach (var check in checks.EnumerateArray()) {
				var status = JsonRead.String(JsonRead.Get(check, "status"));
				if (status is not ("fail" or "warning") || JsonRead.String(JsonRead.Get(check, "name")) == "vscode-extension")
					continue;
				var fix = JsonRead.String(JsonRead.Get(check, "fix"));
				problems.Add((status == "fail" ? "Error: " : "Warning: ") + JsonRead.String(JsonRead.Get(check, "message")) + (fix == null ? "" : "\n  " + fix));
			}
			return problems;
		}

		static IReadOnlyList<string> ReadUrls(JsonElement? urls)
			=> urls is not { ValueKind: JsonValueKind.Array } list ? Array.Empty<string>()
				: list.EnumerateArray().Select(u => JsonRead.String(JsonRead.Get(u, "url"))).OfType<string>().ToArray();

		static IReadOnlyList<string> ReadCommands(JsonElement? commands)
			=> commands is not { ValueKind: JsonValueKind.Object } map ? Array.Empty<string>()
				: map.EnumerateObject().Where(c => JsonRead.String(JsonRead.Get(c.Value, "state")) is null or "Enabled").Select(c => c.Name).ToArray();

		static int? Number(JsonElement? e) => e is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var value) ? value : null;

		static JsonDocument? Parse(string json, string command)
		{
			if (string.IsNullOrWhiteSpace(json))
				return null;
			try {
				return JsonDocument.Parse(json);
			} catch (JsonException) {
				throw new AspireException($"{command} printed something this add-in cannot read. Is the Aspire CLI up to date?");
			}
		}
	}
}
