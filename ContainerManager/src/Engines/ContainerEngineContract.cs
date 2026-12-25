using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Containers
{
	/// <summary>
	/// Adds container engines to the Containers windows. One source may know several, such as the Docker contexts of a computer.
	/// Every method names the engine by <see cref="ContainerEngine.Id"/>. The message of an exception is shown to the user. The IDE asks all
	/// sources at once and does not wait long for one that does not answer.
	/// </summary>
	/// <remarks>
	/// The contract can cross processes: methods only, each with its CancellationToken last, and records that are plain JSON. A later
	/// minor version adds optional members to the records and values to the enums. An enum travels as its number, so a number never gets
	/// another meaning; a reader treats one it does not know as Unknown. A new or changed method needs a new major version.
	/// </remarks>
	public interface IContainerEngineSource
	{
		/// <summary>
		/// The engines on this computer. It must be quick and start nothing: an engine whose program is there but whose service does not
		/// run is listed. One that is not installed is left out.
		/// </summary>
		Task<IReadOnlyList<ContainerEngine>> FindEnginesAsync(CancellationToken cancellationToken);

		/// <summary>Whether the engine can be used now, and what it can do. A service that does not run is a state, not an exception.</summary>
		Task<EngineState> GetStateAsync(string engineId, CancellationToken cancellationToken);

		/// <summary>The resources of the kinds asked for. A kind that cannot be read has its reason in <see cref="EngineResources.Errors"/>.</summary>
		Task<EngineResources> ListAsync(string engineId, IReadOnlyList<ResourceKind> kinds, CancellationToken cancellationToken);

		/// <summary>Does something and returns when it is done, for a pull after minutes. Only what <see cref="EngineState.Operations"/> names is asked for.</summary>
		Task<OperationResult> ExecuteAsync(string engineId, EngineOperation operation, CancellationToken cancellationToken);

		/// <summary>
		/// The command line of something the IDE starts itself: in the Terminal, as the debugger's connection, or as a preview for the
		/// user. It runs nothing. Only what <see cref="EngineState.Commands"/> names is asked for.
		/// </summary>
		Task<EngineCommandLine> GetCommandLineAsync(string engineId, EngineCommand command, CancellationToken cancellationToken);
	}

	/// <param name="Id">
	/// The same at every start, as the user's choice is kept by it, and unique among all sources: it begins with the author's name, such as
	/// <c>opendevelop.docker:desktop-linux</c>. Of two engines with one id the first is taken, and the other is reported in the log.
	/// </param>
	/// <param name="Name">For the user, such as "Docker (OrbStack)".</param>
	/// <param name="ToolName">The program as the user types it, such as <c>docker</c>; the coding agents are told it.</param>
	public sealed record ContainerEngine(string Id, string Name, string ToolName)
	{
		/// <summary>What tells it from its like: the context and where the server is, such as <c>unix:///var/run/docker.sock</c>.</summary>
		public string? Detail { get; init; }
		/// <summary>
		/// Which engine is used while the user has chosen none: the highest. The IDE's own engines: 100 for the one of the system
		/// (Apple's container, WSL containers), 50 for Docker's current context and 40 for its others, 20
		/// for Podman and 10 for its other connections, 0 for one the user added by hand.
		/// </summary>
		public int Priority { get; init; }
	}

	public enum EngineStatus
	{
		Unknown = 0,
		/// <summary>It cannot be used on this computer; the message says why.</summary>
		Unavailable = 1,
		/// <summary>It is installed, but its service does not run.</summary>
		Stopped = 2,
		Running = 3,
	}

	/// <param name="Message">One sentence for the user, such as why it is not available.</param>
	/// <param name="Operations">What <see cref="IContainerEngineSource.ExecuteAsync"/> can do. The windows hide the rest.</param>
	/// <param name="Commands">What <see cref="IContainerEngineSource.GetCommandLineAsync"/> can give.</param>
	public sealed record EngineState(EngineStatus Status, string Message, IReadOnlyList<OperationKind> Operations, IReadOnlyList<CommandKind> Commands)
	{
		public string? Version { get; init; }
		/// <summary>The kinds <see cref="IContainerEngineSource.ListAsync"/> can read.</summary>
		public IReadOnlyList<ResourceKind> Resources { get; init; } = [];
		/// <summary>
		/// The system and architecture of the containers it runs, as in an image's platform, such as <c>linux/arm64</c>; null when it is not
		/// known. An engine that runs Windows containers leaves out what needs a Linux one, such as <see cref="OperationKind.RunScript"/>.
		/// </summary>
		public string? Platform { get; init; }
		/// <summary>The computer that published ports are reached at; null for this one.</summary>
		public string? PublishedHost { get; init; }
		/// <summary>What it takes beyond an image, a name, ports, environment, volumes and a command.</summary>
		public IReadOnlyList<RunFeature> RunFeatures { get; init; } = [];
	}

	public enum ResourceKind
	{
		Unknown = 0,
		Containers = 1,
		Images = 2,
		Volumes = 3,
		Networks = 4,
		Statistics = 5,
		DiskUsage = 6,
		Facts = 7,
	}

	public enum RunFeature
	{
		Unknown = 0,
		Cpus = 1,
		Memory = 2,
		Network = 3,
		VolumeSize = 4,
		Subnet = 5,
		/// <summary>Folders of this computer can be mounted. An engine on another computer mounts its own.</summary>
		HostFolders = 6,
	}

	/// <summary>Lists that were not asked for or could not be read are null.</summary>
	public sealed record EngineResources
	{
		public IReadOnlyList<ContainerResource>? Containers { get; init; }
		public IReadOnlyList<ImageResource>? Images { get; init; }
		public IReadOnlyList<VolumeResource>? Volumes { get; init; }
		public IReadOnlyList<NetworkResource>? Networks { get; init; }
		/// <summary>One sample per running container. An engine may measure for a second or two.</summary>
		public IReadOnlyList<StatisticsSample>? Statistics { get; init; }
		public IReadOnlyList<DiskUsageLine>? DiskUsage { get; init; }
		/// <summary>What the engine says about itself and its computer, such as "Architecture": "arm64".</summary>
		public IReadOnlyList<EngineProperty>? Facts { get; init; }
		public IReadOnlyList<ResourceError> Errors { get; init; } = [];
	}

	public sealed record ResourceError(ResourceKind Kind, string Message);
	public sealed record EngineProperty(string Name, string Value);

	public enum ContainerStatus
	{
		Unknown = 0,
		Created = 1,
		Running = 2,
		Paused = 3,
		Stopping = 4,
		Stopped = 5,
	}

	/// <param name="Id">What the engine's commands take, and what the user sees: the name where there is one.</param>
	public sealed record ContainerResource(string Id, string Image, ContainerStatus Status)
	{
		public string? Address { get; init; }
		public IReadOnlyList<PortMapping> Ports { get; init; } = [];
		public int? Cpus { get; init; }
		public long? MemoryBytes { get; init; }
	}

	public sealed record PortMapping(int HostPort, int ContainerPort)
	{
		public override string ToString() => $"{HostAddress}:{HostPort}->{ContainerPort}/{Protocol}";

		/// <summary>The address of this computer it is published at.</summary>
		public string HostAddress { get; init; } = "0.0.0.0";
		public string Protocol { get; init; } = "tcp";
	}

	/// <param name="Reference">The full name, such as <c>docker.io/library/alpine:latest</c>; the id of an image without one.</param>
	public sealed record ImageResource(string Reference)
	{
		public string? Digest { get; init; }
		public long? SizeBytes { get; init; }
	}

	public sealed record VolumeResource(string Name)
	{
		public string? Driver { get; init; }
		/// <summary>Its capacity, not what is in use.</summary>
		public long? CapacityBytes { get; init; }
		public string? Location { get; init; }
	}

	public sealed record NetworkResource(string Name)
	{
		public string? Driver { get; init; }
		public string? Subnet { get; init; }
		public string? Gateway { get; init; }
		/// <summary>The engine's own, which cannot be deleted.</summary>
		public bool BuiltIn { get; init; }
	}

	/// <param name="ContainerId">As in <see cref="ContainerResource.Id"/>.</param>
	public sealed record StatisticsSample(string ContainerId)
	{
		/// <summary>100 is one core fully used.</summary>
		public double? CpuPercent { get; init; }
		public long? MemoryBytes { get; init; }
		public long? MemoryLimitBytes { get; init; }
		public long? NetworkReceivedBytes { get; init; }
		public long? NetworkSentBytes { get; init; }
		public int? Processes { get; init; }
	}

	/// <param name="Kind">Containers, Images, Volumes or Networks.</param>
	public sealed record DiskUsageLine(ResourceKind Kind, int Total, int Active, long SizeBytes, long ReclaimableBytes);

	public enum OperationKind
	{
		Unknown = 0,
		/// <summary>The engine's service; no target.</summary>
		StartEngine = 1,
		StopEngine = 2,
		StartContainer = 3,
		StopContainer = 4,
		KillContainer = 5,
		DeleteContainer = 6,
		/// <summary>The result's text is the container's description as the engine gives it, usually JSON.</summary>
		InspectContainer = 7,
		PullImage = 8,
		DeleteImage = 9,
		/// <summary>The target is the new volume's name.</summary>
		CreateVolume = 10,
		DeleteVolume = 11,
		CreateNetwork = 12,
		DeleteNetwork = 13,
		/// <summary>Deletes what is unused of a kind: containers that do not run; images, volumes and networks no container uses.</summary>
		Prune = 14,
		/// <summary>Starts a container in the background; the result's text is its id.</summary>
		RunContainer = 15,
		BuildImage = 16,
		/// <summary>Runs a script with the container's <c>sh</c>; the result's text is what it printed.</summary>
		RunScript = 17,
		/// <summary>Copies a folder of this computer into a running container.</summary>
		CopyFolder = 18,
	}

	/// <param name="Target">The id, reference or name it is about; null where there is none.</param>
	public sealed record EngineOperation(OperationKind Kind, string? Target = null)
	{
		/// <summary>For Prune.</summary>
		public ResourceKind? Resource { get; init; }
		/// <summary>For CreateVolume, such as "10G".</summary>
		public string? VolumeSize { get; init; }
		/// <summary>For CreateNetwork, such as "192.168.100.0/24".</summary>
		public string? Subnet { get; init; }
		/// <summary>For RunContainer.</summary>
		public ContainerSpecification? Container { get; init; }
		/// <summary>For BuildImage.</summary>
		public ImageBuild? Build { get; init; }
		/// <summary>For RunScript.</summary>
		public string? Script { get; init; }
		/// <summary>For RunScript: <c>$1</c>, <c>$2</c> and so on.</summary>
		public IReadOnlyList<string> Arguments { get; init; } = [];
		/// <summary>For CopyFolder.</summary>
		public string? SourceFolder { get; init; }
		/// <summary>For CopyFolder: the folder's new path in the container, which must not be there yet.</summary>
		public string? ContainerFolder { get; init; }
	}

	/// <param name="Text">What the operation gives back; empty for most.</param>
	public sealed record OperationResult(string Text = "");

	public sealed record ContainerSpecification(string Image)
	{
		public string? Name { get; init; }
		/// <summary><c>[address:][hostPort:]containerPort[/protocol]</c>.</summary>
		public IReadOnlyList<string> Ports { get; init; } = [];
		/// <summary>A variable without a value is taken from this computer's environment.</summary>
		public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();
		/// <summary><c>source:containerPath[:ro]</c>; the source is a full path of this computer or a volume's name.</summary>
		public IReadOnlyList<string> Volumes { get; init; } = [];
		public int? Cpus { get; init; }
		/// <summary>Such as "512M" or "1G".</summary>
		public string? Memory { get; init; }
		public string? Network { get; init; }
		public string? Entrypoint { get; init; }
		public string? WorkingDirectory { get; init; }
		public IReadOnlyList<string> Command { get; init; } = [];
	}

	public sealed record ImageBuild(string ContextFolder, string Tag)
	{
		/// <summary>The Dockerfile or Containerfile; null for the engine's own choice.</summary>
		public string? File { get; init; }
	}

	public enum CommandKind
	{
		Unknown = 0,
		/// <summary>A shell in the container, with a terminal.</summary>
		Shell = 1,
		/// <summary>The container's output, followed.</summary>
		Logs = 2,
		/// <summary>The start of a command in a running container, whose words the IDE adds. Standard input and output pass unchanged.</summary>
		Exec = 3,
		/// <summary>What RunContainer runs, as a preview.</summary>
		Run = 4,
		/// <summary>A container in front, with a terminal, deleted when it ends.</summary>
		RunInTerminal = 5,
		/// <summary>The same without a terminal: standard input and output pass unchanged, with nothing of the engine in them. The debugger speaks through it.</summary>
		RunAttached = 6,
		/// <summary>What BuildImage runs.</summary>
		Build = 7,
	}

	/// <param name="Container">The container's id for Shell, Logs and Exec.</param>
	public sealed record EngineCommand(CommandKind Kind, string? Container = null)
	{
		/// <summary>For Exec: the user or user id to run as; null for the container's own.</summary>
		public string? User { get; init; }
		/// <summary>For the Run kinds.</summary>
		public ContainerSpecification? Specification { get; init; }
		public ImageBuild? Build { get; init; }
	}

	/// <param name="Executable">A full path.</param>
	/// <param name="Arguments">Passed as they are, never through a shell.</param>
	public sealed record EngineCommandLine(string Executable, IReadOnlyList<string> Arguments)
	{
		/// <summary>Added to the program's environment, such as DOCKER_HOST. The values may be secrets: the IDE shows and logs only the names.</summary>
		public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
	}
}
