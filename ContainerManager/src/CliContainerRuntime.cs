using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// Everything the Docker-style CLIs have in common (Apple's <c>container</c>, Windows' <c>wslc</c>): locate the tool, run one
	/// command, map each operation to its command line. A backend overrides only what differs: command prefixes, a few verbs
	/// and flags, the JSON parsers, and how the service is probed, started and stopped.
	/// </summary>
	public abstract partial class CliContainerRuntime
	{
		readonly Func<string?> locate;
		protected ICommandRunner Runner { get; }

		protected CliContainerRuntime(Func<string?> locate, ICommandRunner runner)
		{
			this.locate = locate;
			Runner = runner;
		}

		// ---- what a backend provides -------------------------------------------------------------------------

		/// <summary>What the user sees of it, and its id.</summary>
		public abstract ContainerEngine Engine { get; }
		public string CliName => Engine.ToolName;
		protected abstract string NotFoundMessage { get; }
		protected abstract IReadOnlyList<ContainerResource> ParseContainers(string json);
		protected abstract IReadOnlyList<ImageResource> ParseImages(string json);
		protected abstract IReadOnlyList<StatisticsSample> ParseStats(string json);
		protected abstract IReadOnlyList<VolumeResource> ParseVolumes(string json);
		protected abstract IReadOnlyList<NetworkResource> ParseNetworks(string json);
		public abstract Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default);
		public abstract Task StartSystemAsync(CancellationToken ct = default);
		public abstract Task StopSystemAsync(CancellationToken ct = default);

		/// <summary>Words before a container verb: none for Apple (<c>container stop x</c>), <c>container</c> for wslc.</summary>
		protected virtual string[] ContainerPrefix => Array.Empty<string>();
		/// <summary>Words before the build verb: none for Apple (<c>container build</c>), <c>image</c> for wslc.</summary>
		protected virtual string[] BuildPrefix => Array.Empty<string>();
		protected virtual string ListVerb => "list";
		protected virtual string JsonFormat => "json";
		protected virtual string CopyVerb => "copy";
		protected virtual string DeleteContainerVerb => "delete";
		protected virtual string DeleteImageVerb => "delete";
		protected virtual string DeleteVolumeVerb => "delete";
		protected virtual string DeleteNetworkVerb => "delete";
		/// <summary>Options that make <c>stats</c> print one sample and exit; a tool that always does so needs none.</summary>
		protected virtual string[] StatsOptions => Array.Empty<string>();
		/// <summary>Options that make a <c>prune</c> verb remove everything unused without asking.</summary>
		protected virtual string[] PruneOptions(ResourceKind target) => Array.Empty<string>();
		protected virtual string FollowFlag => "-f";
		protected virtual string CpusFlag => "-c";

		// ---- shared plumbing ---------------------------------------------------------------------------------

		protected string? LocatedExecutable => locate();
		public bool IsInstalled => locate() != null;

		protected string Executable => locate() ?? throw new ContainerOperationException(NotFoundMessage);

		/// <summary>An id or reference must never be read by the CLI as a flag.</summary>
		protected static string Operand(string value)
		{
			if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
				throw new ContainerOperationException($"'{value}' is not a valid container or image name.");
			return value;
		}

		/// <summary>
		/// Options of the tool itself, which go before the first command word, such as <c>--session name</c> for wslc (it rejects a
		/// global option placed after a subcommand).
		/// </summary>
		protected virtual string[] GlobalOptions => Array.Empty<string>();

		/// <summary>A container command: <see cref="GlobalOptions"/>, prefix, verb, then the operands.</summary>
		protected string[] Container(string verb, params string[] operands) =>
			GlobalOptions.Concat(ContainerPrefix).Append(verb).Concat(operands).ToArray();

		/// <summary>An <c>image</c> command.</summary>
		protected string[] Image(string verb, params string[] operands) =>
			GlobalOptions.Concat(new[] { "image", verb }).Concat(operands).ToArray();

		/// <summary>A <c>volume</c>, <c>network</c> or other noun-verb command.</summary>
		protected string[] Resource(string noun, string verb, params string[] operands) =>
			GlobalOptions.Concat(new[] { noun, verb }).Concat(operands).ToArray();

		protected async Task<string> RunCheckedAsync(IReadOnlyList<string> args, CancellationToken ct)
		{
			var result = await Runner.RunAsync(Executable, args, ct);
			if (!result.Succeeded) {
				var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
				throw new ContainerOperationException($"{System.IO.Path.GetFileNameWithoutExtension(Executable)} {string.Join(' ', args.Take(2))} failed (exit {result.ExitCode}): {detail.Trim()}");
			}
			return result.StandardOutput;
		}

		protected static string FirstLine(params string[] texts) =>
			texts.Select(t => t.Trim()).FirstOrDefault(t => t.Length > 0)?.Split('\n')[0].Trim() ?? "no details";

		// ---- operations --------------------------------------------------------------------------------------

		public virtual async Task<IReadOnlyList<ContainerResource>> ListContainersAsync(CancellationToken ct = default) =>
			ParseContainers(await RunCheckedAsync(Container(ListVerb, "--all", "--format", JsonFormat), ct));

		public virtual async Task<IReadOnlyList<ImageResource>> ListImagesAsync(CancellationToken ct = default) =>
			ParseImages(await RunCheckedAsync(Image(ListVerb, "--format", JsonFormat), ct));

		public virtual Task StartAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("start", Operand(id)), ct);
		public virtual Task StopAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("stop", Operand(id)), ct);
		public virtual Task KillAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("kill", Operand(id)), ct);
		public virtual Task DeleteAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container(DeleteContainerVerb, Operand(id)), ct);
		public virtual Task<string> InspectAsync(string id, CancellationToken ct = default) => RunCheckedAsync(Container("inspect", Operand(id)), ct);
		public virtual Task PullImageAsync(string reference, CancellationToken ct = default) => RunCheckedAsync(Image("pull", Operand(reference)), ct);
		public virtual Task DeleteImageAsync(string reference, CancellationToken ct = default) => RunCheckedAsync(Image(DeleteImageVerb, Operand(reference)), ct);

		public virtual async Task<IReadOnlyList<StatisticsSample>> GetStatsAsync(CancellationToken ct = default) =>
			ParseStats(await RunCheckedAsync(Container("stats", [.. StatsOptions, "--format", JsonFormat]), ct));

		public virtual async Task<IReadOnlyList<VolumeResource>> ListVolumesAsync(CancellationToken ct = default) =>
			ParseVolumes(await RunCheckedAsync(Resource("volume", ListVerb, "--format", JsonFormat), ct));

		public virtual Task CreateVolumeAsync(string name, string? size = null, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("volume", "create", string.IsNullOrWhiteSpace(size) ? new[] { Operand(name) } : new[] { "-s", Operand(size), Operand(name) }), ct);

		public virtual Task DeleteVolumeAsync(string name, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("volume", DeleteVolumeVerb, Operand(name)), ct);

		public virtual async Task<IReadOnlyList<NetworkResource>> ListNetworksAsync(CancellationToken ct = default) =>
			ParseNetworks(await RunCheckedAsync(Resource("network", ListVerb, "--format", JsonFormat), ct));

		public virtual Task CreateNetworkAsync(string name, string? subnet = null, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("network", "create", string.IsNullOrWhiteSpace(subnet) ? new[] { Operand(name) } : new[] { "--subnet", Operand(subnet), Operand(name) }), ct);

		public virtual Task DeleteNetworkAsync(string name, CancellationToken ct = default) =>
			RunCheckedAsync(Resource("network", DeleteNetworkVerb, Operand(name)), ct);

		public virtual Task<IReadOnlyList<EngineProperty>> GetEngineFactsAsync(CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<EngineProperty>>(Array.Empty<EngineProperty>());
		public virtual Task<IReadOnlyList<DiskUsageLine>> GetDiskUsageAsync(CancellationToken ct = default) =>
			Task.FromResult<IReadOnlyList<DiskUsageLine>>(Array.Empty<DiskUsageLine>());

		public virtual Task PruneAsync(ResourceKind target, CancellationToken ct = default) => RunCheckedAsync(target switch {
			ResourceKind.Containers => Container("prune", PruneOptions(target)),
			ResourceKind.Images => Image("prune", PruneOptions(target)),
			ResourceKind.Volumes => Resource("volume", "prune", PruneOptions(target)),
			ResourceKind.Networks => Resource("network", "prune", PruneOptions(target)),
			_ => throw new ArgumentOutOfRangeException(nameof(target)),
		}, ct);

		public IReadOnlyList<string> RunArguments(ContainerSpecification options) =>
			GlobalOptions.Concat(ContainerPrefix).Concat(options.ToArguments(CpusFlag)).ToArray();

		public virtual async Task<string> RunAsync(ContainerSpecification options, CancellationToken ct = default) =>
			(await RunCheckedAsync(RunArguments(options), ct)).Trim();

		public Task<string> BuildAsync(ImageBuild options, CancellationToken ct = default) =>
			RunCheckedAsync(BuildArguments(options), ct);

		string[] BuildArguments(ImageBuild options) =>
			GlobalOptions.Concat(BuildPrefix).Concat(options.ToArguments()).ToArray();

		public EngineCommandLine ShellCommand(string id, string shell = "sh") =>
			CommandLine(Container("exec", "-it", Operand(id), Operand(shell)));

		/// <summary>The start of a command in a running container; the command itself follows.</summary>
		public EngineCommandLine ExecCommand(string id, string? user) =>
			CommandLine(user == null ? Container("exec", "-i", Operand(id)) : Container("exec", "-i", "-u", Operand(user), Operand(id)));

		public Task<string> RunScriptAsync(string id, string script, IReadOnlyList<string> arguments, CancellationToken ct = default) =>
			RunCheckedAsync(Container("exec", new[] { Operand(id), "sh", "-c", script, "sh" }.Concat(arguments).ToArray()), ct);

		public virtual bool SupportsCopy => false;

		public virtual Task CopyToAsync(string id, string folder, string target, CancellationToken ct = default) =>
			SupportsCopy ? RunCheckedAsync(Container(CopyVerb, folder, Operand(id) + ":" + target), ct)
				: throw new ContainerOperationException($"Copying into a container is not available with {CliName}.");

		public EngineCommandLine LogsCommand(string id) =>
			CommandLine(Container("logs", FollowFlag, Operand(id)));

		/// <summary>What keeps the runtime's own progress out of a program's output.</summary>
		protected virtual string[] QuietRunOptions => Array.Empty<string>();

		/// <summary>What a project needs to run from the folders of this computer.</summary>
		protected virtual string[] ProjectRunOptions => Array.Empty<string>();

		public EngineCommandLine ForegroundRunCommand(ContainerSpecification options, bool terminal)
		{
			Operand(options.Image);
			var args = RunArguments(options).ToList();
			int detach = args.IndexOf("-d");
			args.RemoveAt(detach);
			args.InsertRange(detach, terminal ? new[] { "-it", "--rm" } : new[] { "-i", "--rm" }.Concat(QuietRunOptions));
			args.InsertRange(detach, ProjectRunOptions);
			return CommandLine(args);
		}
	}
}
