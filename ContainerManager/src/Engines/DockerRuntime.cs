using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// What Docker and Podman share: the verbs, and an engine that somebody else starts and stops (a desktop program, a service of the
	/// system, <c>podman machine</c>). The engine may be on another computer; it then has no folders of this one, and its ports open there.
	/// </summary>
	public abstract class DockerStyleRuntime : CliContainerRuntime
	{
		readonly string? remoteHost;

		/// <param name="address">Of the engine's server; null when it is not known to be anywhere but here.</param>
		/// <param name="added">What the user added by hand, for an engine that was not found.</param>
		protected DockerStyleRuntime(Func<string?> locate, ICommandRunner runner, string? address, AddedEngine? added) : base(locate, runner)
		{
			remoteHost = RemoteHost(address);
			Added = added;
			ToolEnvironment = added?.Environment ?? base.ToolEnvironment;
		}

		protected AddedEngine? Added { get; }
		protected override IReadOnlyDictionary<string, string> ToolEnvironment { get; }

		string? platform;

		protected override string ListVerb => "ls";
		protected override string[] ContainerPrefix => ["container"];
		protected override string DeleteContainerVerb => "rm";
		protected override string DeleteImageVerb => "rm";
		protected override string DeleteVolumeVerb => "rm";
		protected override string DeleteNetworkVerb => "rm";
		protected override string CopyVerb => "cp";
		protected override string CpusFlag => "--cpus";
		protected override string[] StatsOptions => ["--no-stream"];
		public override bool SupportsCopy => true;

		// SELinux would keep a container from the project's folders. The other way, giving the folders a container's label, changes the user's files.
		protected override string[] ProjectRunOptions => ["--security-opt", "label=disable"];

		protected override IReadOnlyList<ResourceKind> Resources { get; } = [.. BasicResources, ResourceKind.DiskUsage, ResourceKind.Facts];

		protected override IReadOnlyList<RunFeature> RunFeatures => remoteHost == null
			? [RunFeature.Cpus, RunFeature.Memory, RunFeature.Network, RunFeature.Subnet, RunFeature.HostFolders]
			: [RunFeature.Cpus, RunFeature.Memory, RunFeature.Network, RunFeature.Subnet];

		protected override string? PublishedHost => remoteHost;
		protected override string? Platform => platform;
		bool HasLinuxContainers => platform?.StartsWith("windows", StringComparison.Ordinal) != true;

		// What is done with the container's sh needs a Linux container.
		protected override IReadOnlyList<OperationKind> Operations => base.Operations
			.Where(o => o is not (OperationKind.StartEngine or OperationKind.StopEngine) && (o != OperationKind.RunScript || HasLinuxContainers)).ToArray();
		protected override IReadOnlyList<CommandKind> Commands => base.Commands.Where(c => c != CommandKind.Shell || HasLinuxContainers).ToArray();

		/// <summary>What the engine says of itself; null when it does not answer, with the reason.</summary>
		protected async Task<(JsonElement? Info, string Error)> InfoAsync(CancellationToken ct)
		{
			var result = await Runner.RunAsync(Executable, [.. GlobalOptions, "info", "--format", JsonFormat], ct).ConfigureAwait(false);
			JsonElement? info = null;
			try {
				info = ContainerJson.Items(result.StandardOutput).Select(i => (JsonElement?)i).FirstOrDefault();
			} catch (ContainerOperationException) when (!result.Succeeded) {
				// The reason is in the error output.
			}
			// Docker's client describes itself without its engine too, and says there what is wrong.
			if (info is { } i && ContainerJson.Find(i, "ServerErrors") is { ValueKind: JsonValueKind.Array } errors && errors.GetArrayLength() > 0)
				return (null, errors[0].ToString());
			return result.Succeeded && info != null ? (info, "") : (null, FirstLine(result.StandardError, result.StandardOutput));
		}

		/// <summary>The version and the platform, such as "linux/arm64", in the engine's answer.</summary>
		protected abstract (string? Version, string? Platform) Describe(JsonElement info);
		protected abstract string StoppedMessage { get; }

		public override async Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default)
		{
			if (LocatedExecutable == null)
				return new RuntimeStatus(false, false, null, NotFoundMessage);
			var (info, error) = await InfoAsync(ct).ConfigureAwait(false);
			if (info == null)
				return new RuntimeStatus(true, false, null, StoppedMessage + " " + error);
			(string? version, platform) = Describe(info.Value);
			return new RuntimeStatus(true, true, version, $"{Engine.Name} is ready.");
		}

		// Nobody asks for these: they are not among the operations.
		public override Task StartSystemAsync(CancellationToken ct = default) => throw new ContainerOperationException(StoppedMessage);
		public override Task StopSystemAsync(CancellationToken ct = default) => throw new ContainerOperationException($"{Engine.Name} is stopped where it was started.");

		public override Task CreateVolumeAsync(string name, string? size = null, CancellationToken ct = default) =>
			string.IsNullOrWhiteSpace(size) ? base.CreateVolumeAsync(name, null, ct)
				: throw new ContainerOperationException($"{Engine.Name} takes no volume size; leave Size empty.");

		public override async Task<IReadOnlyList<DiskUsageLine>> GetDiskUsageAsync(CancellationToken ct = default) =>
			DockerJson.ParseDiskUsage(await RunCheckedAsync(Resource("system", "df", "--format", JsonFormat), ct).ConfigureAwait(false));

		/// <summary>"aarch64" and "x86_64" are the kernel's names of what images call arm64 and amd64.</summary>
		protected static string? PlatformOf(string? system, string? architecture) => string.IsNullOrEmpty(system) ? null
			: system.ToLowerInvariant() + "/" + architecture?.ToLowerInvariant() switch { "aarch64" => "arm64", "x86_64" => "amd64", var other => other };

		/// <summary>The computer of an address such as ssh://user@host or tcp://host:2375; null for this one.</summary>
		internal static string? RemoteHost(string? address) =>
			Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "ssh" or "tcp" or "http" or "https" && !uri.IsLoopback && uri.Host.Length > 0 ? uri.Host : null;
	}

	/// <summary>
	/// Docker's own command line tool with one of its contexts. Docker Desktop, OrbStack, Colima and Rancher Desktop all bring this tool
	/// and add a context, so they come with it.
	/// </summary>
	public sealed class DockerRuntime : DockerStyleRuntime
	{
		public const string IdPrefix = "opendevelop.docker:";

		readonly string? context, address;

		public DockerRuntime(Func<string?> locate, ICommandRunner runner, string context, string? address = null, bool current = true) : base(locate, runner, address, null)
		{
			(this.context, this.address) = (context, address);
			Engine = new(IdPrefix + context, context == "default" ? "Docker" : $"Docker ({context})", "docker") {
				Detail = address, Priority = current ? 50 : 40,
			};
		}

		/// <summary>Its environment says where the server is; a context would override that.</summary>
		public DockerRuntime(Func<string?> locate, ICommandRunner runner, AddedEngine added) : base(locate, runner, added.Address, added) => (address, Engine) = (added.Address, added.Engine);

		public override ContainerEngine Engine { get; }

		protected override string[] GlobalOptions => context == null ? [] : ["--context", context];
		// "json" by itself is only known since Docker 23.
		protected override string JsonFormat => "{{json .}}";
		protected override string NotFoundMessage => Added?.NotFoundMessage ?? "The 'docker' tool was not found. Install Docker, or a program that brings it, such as OrbStack or Colima.";
		protected override string StoppedMessage => Added != null ? $"{Added.Name} does not answer." : "Docker does not answer. Start Docker, or the program that runs it.";
		// Without --all only the volumes without a name go since Docker 23.
		protected override string[] PruneOptions(ResourceKind target) => target is ResourceKind.Images or ResourceKind.Volumes ? ["--all", "--force"] : ["--force"];

		protected override IReadOnlyList<ContainerResource> ParseContainers(string json) => DockerJson.ParseContainers(json);
		protected override IReadOnlyList<ImageResource> ParseImages(string json) => DockerJson.ParseImages(json);
		protected override IReadOnlyList<StatisticsSample> ParseStats(string json) => DockerJson.ParseStats(json);
		protected override IReadOnlyList<VolumeResource> ParseVolumes(string json) => DockerJson.ParseVolumes(json);
		protected override IReadOnlyList<NetworkResource> ParseNetworks(string json) => DockerJson.ParseNetworks(json);

		protected override (string? Version, string? Platform) Describe(JsonElement info) =>
			(ContainerJson.Str(info, "ServerVersion"), PlatformOf(ContainerJson.Str(info, "OSType"), ContainerJson.Str(info, "Architecture")));

		public override async Task<IReadOnlyList<EngineProperty>> GetEngineFactsAsync(CancellationToken ct = default)
		{
			var (info, error) = await InfoAsync(ct).ConfigureAwait(false);
			return info is { } i ? DockerJson.Facts(("Context", context), ("Address", address), ("Host name", ContainerJson.Str(i, "Name")),
				("Operating system", ContainerJson.Str(i, "OperatingSystem")), ("Processors", ContainerJson.Long(i, "NCPU")?.ToString(CultureInfo.InvariantCulture)),
				("Memory", DockerJson.Size(ContainerJson.Long(i, "MemTotal"))), ("Data folder", ContainerJson.Str(i, "DockerRootDir"))) : throw new ContainerOperationException(error);
		}
	}

	/// <summary>Podman, on this computer or through one of its connections (on macOS and Windows a virtual machine).</summary>
	public sealed class PodmanRuntime : DockerStyleRuntime
	{
		public const string IdPrefix = "opendevelop.podman:";

		readonly string? connection, address;

		/// <param name="connection">Null for what Podman uses by itself.</param>
		public PodmanRuntime(Func<string?> locate, ICommandRunner runner, string? connection = null, string? address = null, bool current = true) : base(locate, runner, address, null)
		{
			(this.connection, this.address) = (connection, address);
			Engine = new(IdPrefix + connection, connection == null ? "Podman" : $"Podman ({connection})", "podman") {
				Detail = address, Priority = current ? 20 : 10,
			};
		}

		public PodmanRuntime(Func<string?> locate, ICommandRunner runner, AddedEngine added) : base(locate, runner, added.Address, added) => (address, Engine) = (added.Address, added.Engine);

		public override ContainerEngine Engine { get; }

		protected override string[] GlobalOptions => connection == null ? [] : ["--connection", connection];
		protected override string NotFoundMessage => Added?.NotFoundMessage ?? "The 'podman' tool was not found. Install Podman.";
		protected override string StoppedMessage => Added != null ? $"{Added.Name} does not answer." : "Podman does not answer. On macOS and Windows its machine must run: podman machine start.";
		// Its volume prune takes every volume that no container uses, and knows no --all.
		protected override string[] PruneOptions(ResourceKind target) => target == ResourceKind.Images ? ["--all", "--force"] : ["--force"];

		// Podman searches the registries of its configuration for a short name, asks which when there are several, and refuses without any.
		public override Task PullImageAsync(string reference, CancellationToken ct = default) => base.PullImageAsync(ContainerFiles.Normalize(Operand(reference)), ct);

		protected override IReadOnlyList<ContainerResource> ParseContainers(string json) => PodmanJson.ParseContainers(json);
		protected override IReadOnlyList<ImageResource> ParseImages(string json) => PodmanJson.ParseImages(json);
		protected override IReadOnlyList<StatisticsSample> ParseStats(string json) => PodmanJson.ParseStats(json);
		protected override IReadOnlyList<VolumeResource> ParseVolumes(string json) => DockerJson.ParseVolumes(json);
		protected override IReadOnlyList<NetworkResource> ParseNetworks(string json) => PodmanJson.ParseNetworks(json);

		protected override (string? Version, string? Platform) Describe(JsonElement info)
		{
			var host = ContainerJson.Find(info, "host") ?? default;
			return (ContainerJson.Find(info, "version") is { } v ? ContainerJson.Str(v, "Version") : null, PlatformOf(ContainerJson.Str(host, "os"), ContainerJson.Str(host, "arch")));
		}

		public override async Task<IReadOnlyList<EngineProperty>> GetEngineFactsAsync(CancellationToken ct = default)
		{
			var (info, error) = await InfoAsync(ct).ConfigureAwait(false);
			if (info is not { } i)
				throw new ContainerOperationException(error);
			var host = ContainerJson.Find(i, "host") ?? default;
			var system = ContainerJson.Find(host, "distribution") ?? default;
			bool? rootless = ContainerJson.Find(host, "security") is { } s ? ContainerJson.Find(s, "rootless")?.ValueKind == JsonValueKind.True : null;
			return DockerJson.Facts(("Connection", connection), ("Address", address), ("Host name", ContainerJson.Str(host, "hostname")),
				("Operating system", (ContainerJson.Str(system, "distribution") + " " + ContainerJson.Str(system, "version")).Trim()),
				("Processors", ContainerJson.Long(host, "cpus")?.ToString(CultureInfo.InvariantCulture)), ("Memory", DockerJson.Size(ContainerJson.Long(host, "memTotal"))),
				("Runs as root", rootless == null ? null : rootless.Value ? "No" : "Yes"),
				("Data folder", ContainerJson.Find(i, "store") is { } store ? ContainerJson.Str(store, "graphRoot") : null));
		}
	}

	/// <summary>What <c>docker</c> prints: one object per line, with texts made for people.</summary>
	public static partial class DockerJson
	{
		public static IReadOnlyList<ContainerResource> ParseContainers(string json) => Named(json, "Names", "ID")
			.Select(c => new ContainerResource(c.Name.Split(',')[0], ContainerJson.Str(c.Item, "Image") ?? "", ContainerJson.ParseState(ContainerJson.Str(c.Item, "State"))) {
				Ports = ParsePorts(ContainerJson.Str(c.Item, "Ports")),
			}).ToArray();

		public static IReadOnlyList<ImageResource> ParseImages(string json)
		{
			var result = new List<ImageResource>();
			foreach (var item in ContainerJson.Items(json)) {
				string? repository = Some(item, "Repository"), tag = Some(item, "Tag"), id = Some(item, "ID");
				if ((repository == null ? id : tag == null ? repository : repository + ":" + tag) is { } reference)
					result.Add(new ImageResource(reference) { Digest = Some(item, "Digest") ?? id, SizeBytes = ParseSize(ContainerJson.Str(item, "Size")) });
			}
			return result;
		}

		public static IReadOnlyList<StatisticsSample> ParseStats(string json) => Named(json, "Name", "ID")
			.Select(s => Sample(s.Name, s.Item, "CPUPerc", "MemUsage", "NetIO", "PIDs")).ToArray();

		internal static StatisticsSample Sample(string id, JsonElement item, string cpu, string memory, string network, string processes)
		{
			var (used, limit) = Pair(ContainerJson.Str(item, memory));
			var (received, sent) = Pair(ContainerJson.Str(item, network));
			return new StatisticsSample(id) {
				CpuPercent = double.TryParse(ContainerJson.Str(item, cpu)?.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double percent) ? percent : null,
				MemoryBytes = used, MemoryLimitBytes = limit, NetworkReceivedBytes = received, NetworkSentBytes = sent,
				Processes = int.TryParse(ContainerJson.Str(item, processes), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ? count : null,
			};
		}

		public static IReadOnlyList<VolumeResource> ParseVolumes(string json) => Named(json, "Name")
			.Select(v => new VolumeResource(v.Name) { Driver = ContainerJson.Str(v.Item, "Driver"), Location = Some(v.Item, "Mountpoint") }).ToArray();

		/// <summary>The listing says nothing of a network's subnet.</summary>
		public static IReadOnlyList<NetworkResource> ParseNetworks(string json) => Named(json, "Name")
			.Select(n => new NetworkResource(n.Name) { Driver = ContainerJson.Str(n.Item, "Driver"), BuiltIn = n.Name is "bridge" or "host" or "none" or "nat" or "ingress" }).ToArray();

		/// <summary>Podman gives the same lines, with the sizes as numbers too. Docker's build cache has no kind of its own.</summary>
		public static IReadOnlyList<DiskUsageLine> ParseDiskUsage(string json)
		{
			var result = new List<DiskUsageLine>();
			foreach (var item in ContainerJson.Items(json)) {
				var kind = ContainerJson.Str(item, "Type") switch { "Images" => ResourceKind.Images, "Containers" => ResourceKind.Containers, "Local Volumes" => ResourceKind.Volumes, _ => ResourceKind.Unknown };
				if (kind != ResourceKind.Unknown)
					result.Add(new DiskUsageLine(kind, Number(item, "TotalCount"), Number(item, "Active"),
						ContainerJson.Long(item, "RawSize") ?? ParseSize(ContainerJson.Str(item, "Size")) ?? 0,
						// "10.8MB (50%)"
						ContainerJson.Long(item, "RawReclaimable") ?? ParseSize(ContainerJson.Str(item, "Reclaimable")?.Split('(')[0]) ?? 0));
			}
			return result;
		}

		static int Number(JsonElement item, string name) =>
			(int)(ContainerJson.Long(item, name) ?? (long.TryParse(ContainerJson.Str(item, name), NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : 0));

		[GeneratedRegex(@"^(?<addr>.+):(?<host>\d+)(-(?<hostEnd>\d+))?->(?<container>\d+)(-\d+)?/(?<proto>\w+)$")]
		private static partial Regex PublishedPorts();

		/// <summary>"0.0.0.0:8080->80/tcp, [::]:8080->80/tcp, 0.0.0.0:7000-7001->7000-7001/udp, 443/tcp". A port open for IPv4 and for IPv6 is one.</summary>
		public static IReadOnlyList<PortMapping> ParsePorts(string? text)
		{
			var result = new List<PortMapping>();
			foreach (string part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				var match = PublishedPorts().Match(part);
				if (!match.Success)
					continue;
				int host = Int("host"), container = Int("container"), last = match.Groups["hostEnd"].Success ? Int("hostEnd") : host;
				string address = match.Groups["addr"].Value;
				for (int i = 0; host + i <= last && i <= ushort.MaxValue; i++) {
					var port = new PortMapping(host + i, container + i) { HostAddress = address, Protocol = match.Groups["proto"].Value };
					if (!(address is "[::]" or "::" && result.Contains(port with { HostAddress = "0.0.0.0" })))
						result.Add(port);
				}
				int Int(string group) => int.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
			}
			return result;
		}

		static (long?, long?) Pair(string? text) => text?.Split('/') is [var first, var second] ? (ParseSize(first), ParseSize(second)) : (null, null);

		[GeneratedRegex(@"^\s*(?<n>\d+(\.\d+)?)\s*(?<p>[kKMGTP]?)(?<i>i?)B\s*$")]
		private static partial Regex SizeText();

		/// <summary>"4.2MB" counts in thousands and "4.2MiB" in 1024s.</summary>
		public static long? ParseSize(string? text)
		{
			var match = SizeText().Match(text ?? "");
			if (!match.Success)
				return null;
			int power = match.Groups["p"].Value is { Length: 1 } prefix ? "KMGTP".IndexOf(char.ToUpperInvariant(prefix[0])) + 1 : 0;
			return (long)Math.Round(double.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture) * Math.Pow(match.Groups["i"].Length > 0 ? 1024 : 1000, power));
		}

		internal static string? Size(long? bytes) => bytes is { } b ? ContainersData.FormatSize(b) : null;

		internal static IReadOnlyList<EngineProperty> Facts(params (string Name, string? Value)[] facts) =>
			facts.Where(f => !string.IsNullOrEmpty(f.Value)).Select(f => new EngineProperty(f.Name, f.Value!)).ToArray();

		static IEnumerable<(string Name, JsonElement Item)> Named(string json, params string[] names) =>
			ContainerJson.Items(json).Select(i => (names.Select(n => Some(i, n)).FirstOrDefault(n => n != null)!, i)).Where(i => i.Item1 != null);

		static string? Some(JsonElement item, string name) => ContainerJson.Str(item, name) is { Length: > 0 } text && text is not ("<none>" or "N/A") ? text : null;
	}

	/// <summary>What <c>podman</c> prints: one list, with values made for programs.</summary>
	public static class PodmanJson
	{
		public static IReadOnlyList<ContainerResource> ParseContainers(string json) => ContainerJson.Items(json)
			.Select(c => new ContainerResource(Texts(c, "Names").FirstOrDefault() ?? ContainerJson.Str(c, "Id") ?? "", ContainerJson.Str(c, "Image") ?? "", ContainerJson.ParseState(ContainerJson.Str(c, "State"))) {
				Ports = Objects(c, "Ports").SelectMany(Ports).ToArray(),
			}).Where(c => c.Id.Length > 0).ToArray();

		/// <summary>One entry stands for a range of ports.</summary>
		static IEnumerable<PortMapping> Ports(JsonElement port)
		{
			if (ContainerJson.Long(port, "host_port") is not { } host || ContainerJson.Long(port, "container_port") is not { } container)
				yield break;
			for (int i = 0; i < Math.Clamp(ContainerJson.Long(port, "range") ?? 1, 1, ushort.MaxValue); i++)
				yield return new PortMapping((int)host + i, (int)container + i) {
					HostAddress = ContainerJson.Str(port, "host_ip") is { Length: > 0 } address ? address : "0.0.0.0", Protocol = ContainerJson.Str(port, "protocol") ?? "tcp",
				};
		}

		/// <summary>An image with several names comes once for each, every time with all of them.</summary>
		public static IReadOnlyList<ImageResource> ParseImages(string json) => ContainerJson.Items(json)
			.SelectMany(i => (Texts(i, "Names") is { Length: > 0 } names ? names : ContainerJson.Str(i, "Id") is { Length: > 0 } id ? [id] : Array.Empty<string>())
				.Select(n => new ImageResource(n) { Digest = ContainerJson.Str(i, "Digest"), SizeBytes = ContainerJson.Long(i, "Size") }))
			.DistinctBy(i => i.Reference).ToArray();

		public static IReadOnlyList<StatisticsSample> ParseStats(string json) => ContainerJson.Items(json)
			.Where(s => !string.IsNullOrEmpty(ContainerJson.Str(s, "name")))
			.Select(s => DockerJson.Sample(ContainerJson.Str(s, "name")!, s, "cpu_percent", "mem_usage", "net_io", "pids")).ToArray();

		public static IReadOnlyList<NetworkResource> ParseNetworks(string json) => ContainerJson.Items(json)
			.Where(n => !string.IsNullOrEmpty(ContainerJson.Str(n, "name")))
			.Select(n => {
				var subnet = Objects(n, "subnets").FirstOrDefault();
				string name = ContainerJson.Str(n, "name")!;
				return new NetworkResource(name) { Driver = ContainerJson.Str(n, "driver"), Subnet = ContainerJson.Str(subnet, "subnet"), Gateway = ContainerJson.Str(subnet, "gateway"), BuiltIn = name == "podman" };
			}).ToArray();

		static IEnumerable<JsonElement> Objects(JsonElement item, string name) =>
			ContainerJson.Find(item, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToArray() : [];

		static string[] Texts(JsonElement item, string name) =>
			ContainerJson.Find(item, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToArray() : [];
	}
}
