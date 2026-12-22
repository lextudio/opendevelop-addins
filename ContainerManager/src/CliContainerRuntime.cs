using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// Everything the Docker-style CLIs have in common (Apple's <c>container</c>, Windows' <c>wslc</c>): locate the tool, run one
	/// command, map each operation to its command line. A backend overrides only what differs: command prefixes, a few verbs
	/// and flags, the JSON parsers, and how the service is probed, started and stopped.
	/// </summary>
	public abstract class CliContainerRuntime : IContainerRuntime
	{
		readonly Func<string?> locate;
		protected ICommandRunner Runner { get; }

		protected CliContainerRuntime(Func<string?> locate, ICommandRunner runner)
		{
			this.locate = locate;
			Runner = runner;
		}

		// ---- what a backend provides -------------------------------------------------------------------------

		public abstract string CliName { get; }
		protected abstract string NotFoundMessage { get; }
		protected abstract IReadOnlyList<ContainerInfo> ParseContainers(string json);
		protected abstract IReadOnlyList<ImageInfo> ParseImages(string json);
		protected abstract IReadOnlyList<ContainerStats> ParseStats(string json);
		protected abstract IReadOnlyList<VolumeInfo> ParseVolumes(string json);
		protected abstract IReadOnlyList<NetworkInfo> ParseNetworks(string json);
		public abstract Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default);
		public abstract Task StartSystemAsync(CancellationToken ct = default);
		public abstract Task StopSystemAsync(CancellationToken ct = default);

		/// <summary>Words before a container verb: none for Apple (<c>container stop x</c>), <c>container</c> for wslc.</summary>
		protected virtual string[] ContainerPrefix => Array.Empty<string>();
		/// <summary>Words before the build verb: none for Apple (<c>container build</c>), <c>image</c> for wslc.</summary>
		protected virtual string[] BuildPrefix => Array.Empty<string>();
		protected virtual string DeleteContainerVerb => "delete";
		protected virtual string DeleteImageVerb => "delete";
		protected virtual string DeleteVolumeVerb => "delete";
		protected virtual string DeleteNetworkVerb => "delete";
		/// <summary>Options that make <c>stats</c> print one sample and exit; a tool that always does so needs none.</summary>
		protected virtual string[] StatsOptions => Array.Empty<string>();
		/// <summary>Options that make a <c>prune</c> verb remove everything unused without asking.</summary>
		protected virtual string[] PruneOptions(PruneTarget target) => Array.Empty<string>();
		protected virtual string FollowFlag => "-f";
		protected virtual string CpusFlag => "-c";

		// ---- shared plumbing ---------------------------------------------------------------------------------

		protected string? LocatedExecutable => locate();

		protected string Executable => locate() ?? throw new ContainerOperationException(NotFoundMessage);

		/// <summary>An id or reference must never be read by the CLI as a flag.</summary>
		protected static string Operand(string value)
		{
			if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
				throw new ContainerOperationException($"'{value}' is not a valid container or image name.");
			return value;
		}

		/// <summary>Options every command takes right after its verb, such as <c>--session name</c> for wslc.</summary>
		protected virtual string[] SessionOptions => Array.Empty<string>();

		/// <summary>A container command: prefix, verb, <see cref="SessionOptions"/>, then the operands.</summary>
		protected string[] Container(string verb, params string[] operands) =>
			ContainerPrefix.Append(verb).Concat(SessionOptions).Concat(operands).ToArray();

		/// <summary>An <c>image</c> command, with the same session options.</summary>
		protected string[] Image(string verb, params string[] operands) =>
			new[] { "image", verb }.Concat(SessionOptions).Concat(operands).ToArray();

		/// <summary>A <c>volume</c> or <c>network</c> command, with the same session options.</summary>
		protected string[] Resource(string noun, string verb, params string[] operands) =>
			new[] { noun, verb }.Concat(SessionOptions).Concat(operands).ToArray();

		protected async Task<string> RunCheckedAsync(IReadOnlyList<string> args, CancellationToken ct)
		{
			var result = await Runner.RunAsync(Executable, args, ct);
			if (!result.Succeeded) {
				var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
				throw new ContainerOperationException($"{System.IO.Path.GetFileNameWithoutExtension(Executable)} {string.Join(' ', args.Take(2))} failed (exit {result.ExitCode}): {detail.Trim()}");
			}
			return result.StandardOutput;
		}

		// ---- operations --------------------------------------------------------------------------------------

		public virtual async Task<IReadOnlyList<ContainerInfo>> ListContainersAsync(CancellationToken ct = default) =>
			ParseContainers(await RunCheckedAsync(Container("list", "--all", "--format", "json"), ct));

		public virtual async Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct = default) =>
			ParseImages(await RunCheckedAsync(Image("list", "--format", "json"), ct));

		public virtual Task StartAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("start", Operand(id)), ct);
		public virtual Task StopAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("stop", Operand(id)), ct);
		public virtual Task KillAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("kill", Operand(id)), ct);
		public virtual Task DeleteAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container(DeleteContainerVerb, Operand(id)), ct);
		public virtual Task<string> InspectAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("inspect", Operand(id)), ct);
		public virtual Task PullImageAsync(string reference, CancellationToken ct = default) => RunCheckedAsync(Image("pull", Operand(reference)), ct);
		public virtual Task DeleteImageAsync(string reference, CancellationToken ct = default) => RunCheckedAsync(Image(DeleteImageVerb, Operand(reference)), ct);

		public virtual async Task<IReadOnlyList<ContainerStats>> GetStatsAsync(CancellationToken ct = default) =>
			ParseStats(await RunCheckedAsync(Container("stats", StatsOptions.Concat(new[] { "--format", "json" }).ToArray()), ct));

		public virtual async Task<IReadOnlyList<VolumeInfo>> ListVolumesAsync(CancellationToken ct = default) =>
			ParseVolumes(await RunCheckedAsync(Resource("volume", "list", "--format", "json"), ct));

		public virtual Task CreateVolumeAsync(string name, string? size = null, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("volume", "create", string.IsNullOrWhiteSpace(size) ? new[] { Operand(name) } : new[] { "-s", Operand(size), Operand(name) }), ct);

		public virtual Task DeleteVolumeAsync(string name, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("volume", DeleteVolumeVerb, Operand(name)), ct);

		public virtual async Task<IReadOnlyList<NetworkInfo>> ListNetworksAsync(CancellationToken ct = default) =>
			ParseNetworks(await RunCheckedAsync(Resource("network", "list", "--format", "json"), ct));

		public virtual Task CreateNetworkAsync(string name, string? subnet = null, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("network", "create", string.IsNullOrWhiteSpace(subnet) ? new[] { Operand(name) } : new[] { "--subnet", Operand(subnet), Operand(name) }), ct);

		public virtual Task DeleteNetworkAsync(string name, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("network", DeleteNetworkVerb, Operand(name)), ct);

		public virtual bool SupportsDiskUsage => false;

		public virtual Task<IReadOnlyList<EngineFact>> GetEngineFactsAsync(CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<EngineFact>>(Array.Empty<EngineFact>());
		public virtual Task<IReadOnlyList<DiskUsage>> GetDiskUsageAsync(CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<DiskUsage>>(Array.Empty<DiskUsage>());

		public virtual Task PruneAsync(PruneTarget target, CancellationToken ct = default) => RunCheckedAsync(target switch {
			PruneTarget.Containers => Container("prune", PruneOptions(target)),
			PruneTarget.Images => Image("prune", PruneOptions(target)),
			PruneTarget.Volumes => Resource("volume", "prune", PruneOptions(target)),
			PruneTarget.Networks => Resource("network", "prune", PruneOptions(target)),
			_ => throw new ArgumentOutOfRangeException(nameof(target)),
		}, ct);

		public IReadOnlyList<string> RunArguments(RunOptions options)
		{
			var args = options.ToArguments(CpusFlag).ToList();
			args.InsertRange(1, SessionOptions); // after "run", before its operands
			return ContainerPrefix.Concat(args).ToArray();
		}

		public virtual async Task<string> RunAsync(RunOptions options, CancellationToken ct = default) =>
			(await RunCheckedAsync(RunArguments(options), ct)).Trim();

		public Task<string> BuildAsync(BuildOptions options, CancellationToken ct = default) =>
			RunCheckedAsync(BuildArguments(options), ct);

		string[] BuildArguments(BuildOptions options)
		{
			var args = options.ToArguments().ToList();
			args.InsertRange(1, SessionOptions);
			return BuildPrefix.Concat(args).ToArray();
		}

		public TerminalCommand ShellCommand(string id, string shell = "sh") =>
			new(Executable, Container("exec", "-it", Operand(id), Operand(shell)));

		public TerminalCommand ExecCommand(string id, string user) =>
			new(Executable, Container("exec", "-i", "-u", Operand(user), Operand(id)));

		public Task<string> RunScriptAsync(string id, string script, IReadOnlyList<string> arguments, CancellationToken ct = default) =>
			RunCheckedAsync(Container("exec", new[] { Operand(id), "sh", "-c", script, "sh" }.Concat(arguments).ToArray()), ct);

		public virtual bool SupportsCopy => false;

		public virtual Task CopyToAsync(string id, string folder, string target, CancellationToken ct = default) =>
			throw new ContainerOperationException($"Copying into a container is not available with {CliName}.");

		public TerminalCommand LogsCommand(string id) =>
			new(Executable, Container("logs", FollowFlag, Operand(id)));

		/// <summary>What keeps the runtime's own progress out of a program's output.</summary>
		protected virtual string[] QuietRunOptions => Array.Empty<string>();

		public TerminalCommand ForegroundRunCommand(RunOptions options, bool terminal)
		{
			Operand(options.Image);
			var args = RunArguments(options).ToList();
			int detach = args.IndexOf("-d");
			args.RemoveAt(detach);
			args.InsertRange(detach, terminal ? new[] { "-it", "--rm" } : new[] { "-i", "--rm" }.Concat(QuietRunOptions));
			return new(Executable, args);
		}
	}
}
