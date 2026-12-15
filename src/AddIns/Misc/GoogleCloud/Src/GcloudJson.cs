using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ICSharpCode.GoogleCloud
{
	/// <summary>
	/// Reads the output of the gcloud commands in <see cref="GcloudCommands"/>. Every field is optional and keys match without
	/// regard to case, because gcloud's output may change between releases. The shapes are the documented
	/// Cloud SDK ones written from knowledge, not captured from a real run: docs/design.md, Phase 0, replaces the test
	/// samples with captured output.
	/// </summary>
	public static class GcloudJson
	{
		public static string? ParseVersion(string text)
		{
			var match = Regex.Match(text, @"Google Cloud SDK\s+(\S+)");
			return match.Success ? match.Groups[1].Value : null;
		}

		public static GcloudConfig ParseConfig(string json)
		{
			var root = Parse(json);
			string? Section(string section, string key) => Get(Get(root, section), key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
			return new GcloudConfig(Section("core", "account"), Section("core", "project"), Section("run", "region") ?? Section("compute", "region"));
		}

		public static IReadOnlyList<GcloudAccount> ParseAccounts(string json)
		{
			var root = Parse(json);
			if (root is not { ValueKind: JsonValueKind.Array })
				return Array.Empty<GcloudAccount>();
			var list = new List<GcloudAccount>();
			foreach (var item in root.Value.EnumerateArray()) {
				var account = String(Get(item, "account"));
				if (account != null)
					list.Add(new GcloudAccount(account, string.Equals(String(Get(item, "status")), "ACTIVE", StringComparison.OrdinalIgnoreCase)));
			}
			return list;
		}

		public static IReadOnlyList<CloudRunService> ParseServices(string json)
		{
			var root = Parse(json);
			if (root is not { ValueKind: JsonValueKind.Array })
				return Array.Empty<CloudRunService>();
			var list = new List<CloudRunService>();
			foreach (var item in root.Value.EnumerateArray()) {
				var metadata = Get(item, "metadata");
				var name = String(Get(metadata, "name"));
				if (name == null)
					continue;
				var region = String(Get(Get(metadata, "labels"), "cloud.googleapis.com/location")) ?? "";
				var status = Get(item, "status");
				list.Add(new CloudRunService(name, region, String(Get(status, "url")), IsReady(status), String(Get(status, "latestReadyRevisionName"))));
			}
			return list.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Region, StringComparer.Ordinal).ToList();
		}

		static bool? IsReady(JsonElement? status)
		{
			if (Get(status, "conditions") is not { ValueKind: JsonValueKind.Array } conditions)
				return null;
			foreach (var condition in conditions.EnumerateArray())
				if (string.Equals(String(Get(condition, "type")), "Ready", StringComparison.OrdinalIgnoreCase))
					return string.Equals(String(Get(condition, "status")), "True", StringComparison.OrdinalIgnoreCase);
			return null;
		}

		static JsonElement? Parse(string json)
		{
			if (string.IsNullOrWhiteSpace(json))
				return null;
			try {
				return JsonDocument.Parse(json).RootElement.Clone();
			} catch (JsonException) {
				throw new GcloudException("gcloud printed output that is not JSON: " + Truncate(json));
			}
		}

		static JsonElement? Get(JsonElement? element, string name)
		{
			if (element is not { ValueKind: JsonValueKind.Object } e)
				return null;
			foreach (var property in e.EnumerateObject())
				if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
					return property.Value;
			return null;
		}

		static string? String(JsonElement? element) => element is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;

		static string Truncate(string text) => text.Length <= 200 ? text.Trim() : text[..200].Trim() + "...";
	}
}
