using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ICSharpCode.AwsLambda
{
	/// <summary>Reads the output of the aws commands. Every field is optional and keys match without regard to case.</summary>
	public static class AwsJson
	{
		/// <summary>"aws-cli/2.17.0 Python/3.12 ..." gives "2.17.0" (aws prints its version on stdout in v2, on stderr in v1).</summary>
		public static string? ParseVersion(string text)
		{
			var match = Regex.Match(text, @"aws-cli/(\S+)");
			return match.Success ? match.Groups[1].Value : null;
		}

		public static AwsIdentity ParseIdentity(string json)
		{
			var root = Parse(json);
			return new AwsIdentity(String(Get(root, "Account")), String(Get(root, "Arn")));
		}

		public static IReadOnlyList<LambdaFunction> ParseFunctions(string json)
		{
			var root = Parse(json);
			if (Get(root, "Functions") is not { ValueKind: JsonValueKind.Array } functions)
				return Array.Empty<LambdaFunction>();
			var list = new List<LambdaFunction>();
			foreach (var item in functions.EnumerateArray()) {
				var name = String(Get(item, "FunctionName"));
				if (name == null)
					continue;
				list.Add(new LambdaFunction(name, String(Get(item, "Runtime")), String(Get(item, "FunctionArn")), String(Get(item, "LastModified")),
					String(Get(item, "State")), Get(item, "MemorySize") is { ValueKind: JsonValueKind.Number } m && m.TryGetInt32(out var size) ? size : null));
			}
			return list.OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
		}

		static JsonElement? Parse(string json)
		{
			if (string.IsNullOrWhiteSpace(json))
				return null;
			try {
				return JsonDocument.Parse(json).RootElement.Clone();
			} catch (JsonException) {
				throw new AwsException("aws printed output that is not JSON: " + Truncate(json));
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
