using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// Tolerant parsing of <c>container list|image list --format json</c>. The CLI's JSON is not a documented
	/// contract, so keys are matched case-insensitively against several candidates and missing fields become null.
	/// </summary>
	public static class ContainerJson
	{
		public static IReadOnlyList<ContainerResource> ParseContainers(string json)
		{
			var result = new List<ContainerResource>();
			foreach (var item in Items(json)) {
				var cfg = Find(item, "configuration") ?? item;
				var id = Str(cfg, "id") ?? Str(item, "id") ?? Str(item, "name");
				if (string.IsNullOrEmpty(id))
					continue;
				var imageNode = Find(cfg, "image");
				var image = imageNode is { ValueKind: JsonValueKind.String }
					? imageNode.Value.GetString()
					: imageNode is { } n ? Str(n, "reference") ?? Str(n, "name") : null;
				var resources = Find(cfg, "resources");
				result.Add(new ContainerResource(id!, image ?? "", ParseState(StateText(item))) {
					Address = Address(item),
					Ports = Ports(Find(cfg, "publishedPorts") ?? Find(cfg, "ports")),
					Cpus = resources is { } r ? Int(r, "cpus") : null,
					MemoryBytes = resources is { } m ? Long(m, "memoryInBytes") ?? Long(m, "memory") : null,
				});
			}
			return result;
		}

		public static IReadOnlyList<ImageResource> ParseImages(string json)
		{
			var result = new List<ImageResource>();
			foreach (var item in Items(json)) {
				var cfg = Find(item, "configuration") ?? item;
				var reference = Str(cfg, "name") ?? Str(cfg, "reference") ?? Str(item, "reference") ?? Str(item, "name");
				if (string.IsNullOrEmpty(reference))
					continue;
				var descriptor = Find(cfg, "descriptor") ?? Find(item, "descriptor");
				var variants = Find(item, "variants");
				long? variantSize = variants is { ValueKind: JsonValueKind.Array } va && va.GetArrayLength() > 0 ? Long(va[0], "size") : null;
				result.Add(new ImageResource(reference!) {
					Digest = (descriptor is { } d ? Str(d, "digest") : null) ?? Str(item, "digest"),
					SizeBytes = variantSize ?? (descriptor is { } d2 ? Long(d2, "size") : null) ?? Long(item, "size"),
				});
			}
			return result;
		}

		public static IReadOnlyList<StatisticsSample> ParseStats(string json)
		{
			var result = new List<StatisticsSample>();
			foreach (var item in Items(json)) {
				var id = Str(item, "id");
				if (string.IsNullOrEmpty(id))
					continue;
				// cpuUtilization is a fraction of one core: 1 is one core fully used.
				var cpu = Find(item, "cpuUtilization") is { ValueKind: JsonValueKind.Number } c ? c.GetDouble() * 100 : (double?)null;
				result.Add(new StatisticsSample(id!) {
					CpuPercent = cpu, MemoryBytes = Long(item, "memoryUsageBytes"), MemoryLimitBytes = Long(item, "memoryLimitBytes"),
					NetworkReceivedBytes = Long(item, "networkRxBytes"), NetworkSentBytes = Long(item, "networkTxBytes"), Processes = Int(item, "numProcesses"),
				});
			}
			return result;
		}

		public static IReadOnlyList<VolumeResource> ParseVolumes(string json)
		{
			var result = new List<VolumeResource>();
			foreach (var item in Items(json)) {
				var cfg = Find(item, "configuration") ?? item;
				var name = Str(cfg, "name") ?? Str(item, "id");
				if (!string.IsNullOrEmpty(name))
					result.Add(new VolumeResource(name!) { Driver = Str(cfg, "driver"), CapacityBytes = Long(cfg, "sizeInBytes"), Location = Str(cfg, "source") });
			}
			return result;
		}

		public static IReadOnlyList<NetworkResource> ParseNetworks(string json)
		{
			var result = new List<NetworkResource>();
			foreach (var item in Items(json)) {
				var cfg = Find(item, "configuration") ?? item;
				var name = Str(cfg, "name") ?? Str(cfg, "id") ?? Str(item, "id");
				if (string.IsNullOrEmpty(name))
					continue;
				var status = Find(item, "status") ?? item;
				var role = Find(cfg, "labels") is { } labels ? Str(labels, "com.apple.container.resource.role") : null;
				result.Add(new NetworkResource(name!) {
					Driver = Str(cfg, "mode"), Subnet = Str(status, "ipv4Subnet"), Gateway = Str(status, "ipv4Gateway"), BuiltIn = role == "builtin" || name == "default",
				});
			}
			return result;
		}

		/// <summary><c>system df</c>: one object with a member per kind.</summary>
		public static IReadOnlyList<DiskUsageLine> ParseDiskUsage(string json)
		{
			var result = new List<DiskUsageLine>();
			foreach (var item in Items(json))
				foreach (var kind in new[] { ResourceKind.Containers, ResourceKind.Images, ResourceKind.Volumes })
					if (Find(item, kind.ToString()) is { ValueKind: JsonValueKind.Object } e)
						result.Add(new DiskUsageLine(kind, Int(e, "total") ?? 0, Int(e, "active") ?? 0, Long(e, "sizeInBytes") ?? 0, Long(e, "reclaimable") ?? 0));
			return result;
		}

		/// <summary>The host and paths of <c>container system status --format json</c>; empty when the text is no such report.</summary>
		public static IReadOnlyList<EngineProperty> ParseEngineFacts(string json)
		{
			var facts = new List<EngineProperty>();
			JsonElement root;
			try {
				using var document = JsonDocument.Parse(json);
				root = document.RootElement.Clone();
			} catch (JsonException) {
				return facts;
			}
			if (root.ValueKind != JsonValueKind.Object)
				return facts;
			void Add(string name, JsonElement? section, string key)
			{
				if (section is { ValueKind: JsonValueKind.Object } s && (Str(s, key) ?? Int(s, key)?.ToString()) is { Length: > 0 } value)
					facts.Add(new EngineProperty(name, value));
			}
			Add("API server", Find(root, "server"), "version");
			Add("Host system", Find(root, "host"), "operatingSystem");
			Add("Architecture", Find(root, "host"), "architecture");
			Add("Processors", Find(root, "host"), "cpus");
			Add("Data folder", Find(root, "paths"), "appRoot");
			Add("Installed in", Find(root, "paths"), "installRoot");
			return facts;
		}

		public static ContainerStatus ParseState(string? value) => value?.Trim().ToLowerInvariant() switch {
			"running" => ContainerStatus.Running,
			"stopped" or "exited" or "dead" => ContainerStatus.Stopped,
			"stopping" or "removing" => ContainerStatus.Stopping,
			"created" or "configured" or "initialized" => ContainerStatus.Created,
			"paused" => ContainerStatus.Paused,
			_ => ContainerStatus.Unknown,
		};

		internal static IEnumerable<JsonElement> Items(string json)
		{
			if (string.IsNullOrWhiteSpace(json))
				return Array.Empty<JsonElement>();
			JsonDocument doc;
			try {
				doc = JsonDocument.Parse(json);
			} catch (JsonException ex) {
				// Some CLIs print one JSON object per line instead of one array.
				var lines = json.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				var items = new List<JsonElement>();
				try {
					foreach (var line in lines) {
						using var d = JsonDocument.Parse(line);
						if (d.RootElement.ValueKind == JsonValueKind.Object)
							items.Add(d.RootElement.Clone());
					}
				} catch (JsonException) {
					throw new ContainerOperationException("The container tool returned output that is not JSON: " + ex.Message);
				}
				return items;
			}
			var root = doc.RootElement.Clone();
			doc.Dispose();
			return root.ValueKind switch {
				JsonValueKind.Array => root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList(),
				JsonValueKind.Object => new[] { root },
				_ => Array.Empty<JsonElement>(),
			};
		}

		/// <summary>Real CLI output nests the state as <c>status.state</c>; a plain string status is also accepted.</summary>
		static string? StateText(JsonElement item)
		{
			var status = Find(item, "status");
			if (status is { ValueKind: JsonValueKind.String } s)
				return s.GetString();
			return (status is { } o ? Str(o, "state") : null) ?? Str(item, "state");
		}

		static string? Address(JsonElement item)
		{
			var status = Find(item, "status");
			var networks = (status is { } st ? Find(st, "networks") : null) ?? Find(item, "networks");
			if (networks is { ValueKind: JsonValueKind.Array } arr) {
				foreach (var n in arr.EnumerateArray()) {
					var a = n.ValueKind == JsonValueKind.String ? n.GetString() : Str(n, "ipv4Address") ?? Str(n, "address");
					if (!string.IsNullOrEmpty(a))
						return a;
				}
			}
			return null;
		}

		static IReadOnlyList<PortMapping> Ports(JsonElement? node)
		{
			var list = new List<PortMapping>();
			if (node is { ValueKind: JsonValueKind.Array } arr) {
				foreach (var p in arr.EnumerateArray()) {
					var host = Int(p, "hostPort");
					var container = Int(p, "containerPort");
					if (host is null || container is null)
						continue;
					list.Add(new PortMapping(host.Value, container.Value) { HostAddress = Str(p, "hostAddress") ?? "0.0.0.0", Protocol = Str(p, "proto") ?? Str(p, "protocol") ?? "tcp" });
				}
			}
			return list;
		}

		internal static JsonElement? Find(JsonElement element, string name)
		{
			if (element.ValueKind != JsonValueKind.Object)
				return null;
			foreach (var p in element.EnumerateObject())
				if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
					return p.Value;
			return null;
		}

		internal static string? Str(JsonElement element, string name) =>
			Find(element, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

		internal static long? Long(JsonElement element, string name) => Find(element, name) switch {
			{ ValueKind: JsonValueKind.Number } v when v.TryGetInt64(out var l) => l,
			_ => null,
		};

		static int? Int(JsonElement element, string name) => Long(element, name) is { } l && l <= int.MaxValue ? (int)l : null;
	}
}
