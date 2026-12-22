using System.Threading;
using System.Threading.Tasks;

using System;
using System.Collections.Generic;

namespace ICSharpCode.ContainerManager
{
	public enum ContainerState
	{
		Unknown,
		Created,
		Running,
		Stopping,
		Stopped,
	}

	public sealed record PublishedPort(string HostAddress, int HostPort, int ContainerPort, string Protocol)
	{
		public override string ToString() => $"{HostAddress}:{HostPort}->{ContainerPort}/{Protocol}";
	}

	public sealed record ContainerInfo(
		string Id,
		string Image,
		ContainerState State,
		string? Address,
		IReadOnlyList<PublishedPort> Ports,
		int? Cpus,
		long? MemoryBytes);

	public sealed record ImageInfo(string Reference, string? Digest, long? SizeBytes);

	/// <summary>One sample of a running container's use of the machine.</summary>
	/// <param name="CpuPercent">100 is one core fully used, as the CLIs print it.</param>
	public sealed record ContainerStats(
		string Id,
		double? CpuPercent,
		long? MemoryBytes,
		long? MemoryLimitBytes,
		long? NetworkReceivedBytes,
		long? NetworkSentBytes,
		int? Processes);

	/// <param name="SizeBytes">The volume's capacity where the tool reports one; it is not the space in use.</param>
	public sealed record VolumeInfo(string Name, string? Driver, long? SizeBytes, string? Source);

	/// <param name="BuiltIn">The runtime's own network, which cannot be deleted.</param>
	public sealed record NetworkInfo(string Name, string? Mode, string? Subnet, string? Gateway, bool BuiltIn);

	/// <summary>One line of the runtime's disk usage report, such as "Images".</summary>
	public sealed record DiskUsage(PruneTarget Kind, int Total, int Active, long SizeBytes, long ReclaimableBytes);

	/// <summary>What a clean-up removes: always only what no container uses, and stopped containers.</summary>
	public enum PruneTarget
	{
		Containers,
		Images,
		Volumes,
		Networks,
	}

	/// <summary>One line of what the runtime says about itself, such as "Architecture: arm64".</summary>
	public sealed record EngineFact(string Name, string Value);

	public sealed record RuntimeStatus(bool Available, bool ServiceRunning, string? Version, string Detail);

	/// <summary>A failed <c>container</c> invocation; <see cref="Message"/> carries its stderr.</summary>
	public sealed class ContainerOperationException : Exception
	{
		public ContainerOperationException(string message) : base(message) { }
	}

	public sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError)
	{
		public bool Succeeded => ExitCode == 0;
	}

	/// <summary>Spawns a process with an explicit argument list; never a shell string.</summary>
	public interface ICommandRunner
	{
		System.Threading.Tasks.Task<CommandResult> RunAsync(
			string executable, IReadOnlyList<string> arguments, System.Threading.CancellationToken cancellationToken = default);
	}

	public interface IContainerRuntime
	{
		Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default);
		Task StartSystemAsync(CancellationToken ct = default);
		Task StopSystemAsync(CancellationToken ct = default);
		Task<IReadOnlyList<ContainerInfo>> ListContainersAsync(CancellationToken ct = default);
		Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct = default);
		Task StartAsync(string id, CancellationToken ct = default);
		Task StopAsync(string id, CancellationToken ct = default);
		Task KillAsync(string id, CancellationToken ct = default);
		Task DeleteAsync(string id, CancellationToken ct = default);
		Task<string> InspectAsync(string id, CancellationToken ct = default);
		Task PullImageAsync(string reference, CancellationToken ct = default);
		Task DeleteImageAsync(string reference, CancellationToken ct = default);
		/// <summary>Runs a detached container and returns the id the CLI printed.</summary>
		Task<string> RunAsync(RunOptions options, CancellationToken ct = default);
		Task<string> BuildAsync(BuildOptions options, CancellationToken ct = default);

		/// <summary>One sample per running container. The tool measures over a second or two before it answers.</summary>
		Task<IReadOnlyList<ContainerStats>> GetStatsAsync(CancellationToken ct = default);
		Task<IReadOnlyList<VolumeInfo>> ListVolumesAsync(CancellationToken ct = default);
		/// <param name="size">The capacity as the CLI accepts it, for example "10G"; null for the default.</param>
		Task CreateVolumeAsync(string name, string? size = null, CancellationToken ct = default);
		Task DeleteVolumeAsync(string name, CancellationToken ct = default);
		Task<IReadOnlyList<NetworkInfo>> ListNetworksAsync(CancellationToken ct = default);
		/// <param name="subnet">For example "192.168.100.0/24"; null lets the runtime choose.</param>
		Task CreateNetworkAsync(string name, string? subnet = null, CancellationToken ct = default);
		Task DeleteNetworkAsync(string name, CancellationToken ct = default);
		/// <summary>Whether <see cref="GetDiskUsageAsync"/> works; a tool without such a report returns an empty list.</summary>
		bool SupportsDiskUsage { get; }
		Task<IReadOnlyList<DiskUsage>> GetDiskUsageAsync(CancellationToken ct = default);
		/// <summary>The computer and the engine as the tool describes them; empty for a tool that does not.</summary>
		Task<IReadOnlyList<EngineFact>> GetEngineFactsAsync(CancellationToken ct = default);
		/// <summary>Deletes everything unused of one kind: stopped containers, or images, volumes and networks no container uses.</summary>
		Task PruneAsync(PruneTarget target, CancellationToken ct = default);

		/// <summary>The CLI's name as the user types it ("container", "wslc"), for showing command lines.</summary>
		string CliName { get; }
		/// <summary>The exact arguments <see cref="RunAsync"/> will pass, for the New Container preview.</summary>
		IReadOnlyList<string> RunArguments(RunOptions options);

		/// <summary>The executable plus arguments for an interactive command (shell, follow logs), for the Terminal pad.</summary>
		TerminalCommand ShellCommand(string id, string shell = "sh");
		TerminalCommand LogsCommand(string id);
		/// <summary>
		/// Runs a container in front, removed when it ends: with a terminal, or with its input and output passed on unchanged for
		/// a program to talk to it.
		/// </summary>
		TerminalCommand ForegroundRunCommand(RunOptions options, bool terminal);

		/// <summary>The start of a command in a running container as one of its users, input and output passed on unchanged; the command itself follows.</summary>
		TerminalCommand ExecCommand(string id, string user);
		/// <summary>Runs a script with the container's <c>sh</c> and returns what it printed.</summary>
		Task<string> RunScriptAsync(string id, string script, IReadOnlyList<string> arguments, CancellationToken ct = default);
		/// <summary>Whether <see cref="CopyToAsync"/> works.</summary>
		bool SupportsCopy { get; }
		/// <summary>Copies a folder of this computer into a running container, as <paramref name="target"/>, which must not be there yet.</summary>
		Task CopyToAsync(string id, string folder, string target, CancellationToken ct = default);
	}

	public sealed record TerminalCommand(string Executable, IReadOnlyList<string> Arguments);

	public sealed record BuildOptions(string ContextDirectory, string Tag, string? File = null)
	{
		public IReadOnlyList<string> ToArguments()
		{
			var args = new List<string> { "build", "-t", Tag };
			if (!string.IsNullOrWhiteSpace(File)) {
				args.Add("-f");
				args.Add(File!);
			}
			args.Add(ContextDirectory);
			return args;
		}
	}

	public sealed record RunOptions
	{
		public string Image { get; init; } = "";
		public string? Name { get; init; }
		/// <summary>"host:container" or "host:container/proto" entries.</summary>
		public IReadOnlyList<string> Ports { get; init; } = Array.Empty<string>();
		/// <summary>"KEY=value" entries.</summary>
		public IReadOnlyList<string> Environment { get; init; } = Array.Empty<string>();
		/// <summary>"hostPath:containerPath" entries.</summary>
		public IReadOnlyList<string> Volumes { get; init; } = Array.Empty<string>();
		public int? Cpus { get; init; }
		/// <summary>Memory with unit suffix as the CLI accepts it, for example "1G" or "512M".</summary>
		public string? Memory { get; init; }
		/// <summary>What runs instead of the image's own entry point; null for that one.</summary>
		public string? Entrypoint { get; init; }
		/// <summary>The directory the command starts in; null for the image's.</summary>
		public string? WorkingDirectory { get; init; }
		/// <summary>The network to attach to; null for the runtime's default.</summary>
		public string? Network { get; init; }
		public IReadOnlyList<string> Command { get; init; } = Array.Empty<string>();

		/// <summary>The one place the Run form becomes arguments; the pad shows this exact list before running it.</summary>
		/// <param name="cpusFlag">The CLI's flag for the CPU count: Apple's tool takes <c>-c</c>, wslc takes <c>--cpus</c>.</param>
		public IReadOnlyList<string> ToArguments(string cpusFlag = "-c")
		{
			if (string.IsNullOrWhiteSpace(Image))
				throw new ContainerOperationException("An image is required.");
			var args = new List<string> { "run", "-d" };
			if (!string.IsNullOrWhiteSpace(Name)) { args.Add("--name"); args.Add(Name!); }
			foreach (var p in Ports) { args.Add("-p"); args.Add(p); }
			foreach (var e in Environment) { args.Add("-e"); args.Add(e); }
			foreach (var v in Volumes) { args.Add("-v"); args.Add(v); }
			if (Cpus is > 0) { args.Add(cpusFlag); args.Add(Cpus.Value.ToString()); }
			if (!string.IsNullOrWhiteSpace(Memory)) { args.Add("-m"); args.Add(Memory!); }
			if (!string.IsNullOrWhiteSpace(Network)) { args.Add("--network"); args.Add(Network!); }
			if (!string.IsNullOrWhiteSpace(WorkingDirectory)) { args.Add("-w"); args.Add(WorkingDirectory!); }
			if (!string.IsNullOrWhiteSpace(Entrypoint)) { args.Add("--entrypoint"); args.Add(Entrypoint!); }
			args.Add(Image);
			args.AddRange(Command);
			return args;
		}
	}
}
