using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	// How a command line tool meets the contract of IContainerEngineSource, without the engine's id.
	public abstract partial class CliContainerRuntime
	{
		protected static readonly IReadOnlyList<ResourceKind> BasicResources =
			[ResourceKind.Containers, ResourceKind.Images, ResourceKind.Volumes, ResourceKind.Networks, ResourceKind.Statistics];

		static readonly IReadOnlyList<OperationKind> allOperations = Enum.GetValues<OperationKind>().Where(o => o != OperationKind.Unknown).ToArray();
		static readonly IReadOnlyList<CommandKind> allCommands = Enum.GetValues<CommandKind>().Where(c => c != CommandKind.Unknown).ToArray();

		protected abstract IReadOnlyList<RunFeature> RunFeatures { get; }
		protected virtual IReadOnlyList<ResourceKind> Resources => BasicResources;
		protected virtual IReadOnlyList<OperationKind> Operations => allOperations.Where(o => o != OperationKind.CopyFolder || SupportsCopy).ToArray();
		protected virtual IReadOnlyList<CommandKind> Commands => allCommands;
		/// <summary>The computer whose ports a container opens, when it is not this one.</summary>
		protected virtual string? PublishedHost => null;
		/// <summary>An engine of this computer runs containers of its architecture.</summary>
		protected virtual string? Platform => RuntimeInformation.OSArchitecture switch { Architecture.Arm64 => "linux/arm64", Architecture.X64 => "linux/amd64", _ => null };
		/// <summary>Added to the tool's environment.</summary>
		protected virtual IReadOnlyDictionary<string, string> ToolEnvironment { get; } = new Dictionary<string, string>();

		EngineCommandLine CommandLine(IReadOnlyList<string> arguments) => new(Executable, arguments) { Environment = ToolEnvironment };

		public async Task<EngineState> GetStateAsync(CancellationToken ct)
		{
			var status = await GetStatusAsync(ct).ConfigureAwait(false);
			return new EngineState(!status.Available ? EngineStatus.Unavailable : status.ServiceRunning ? EngineStatus.Running : EngineStatus.Stopped,
				status.Detail, Operations, Commands) {
				Version = status.Version, Resources = Resources, RunFeatures = RunFeatures, Platform = Platform, PublishedHost = PublishedHost,
			};
		}

		public async Task<EngineResources> ListAsync(IReadOnlyList<ResourceKind> kinds, CancellationToken ct)
		{
			var errors = new List<ResourceError>();
			async Task<IReadOnlyList<T>?> Read<T>(ResourceKind kind, Func<CancellationToken, Task<IReadOnlyList<T>>> list)
			{
				if (!kinds.Contains(kind) || !Resources.Contains(kind))
					return null;
				try {
					return await list(ct).ConfigureAwait(false);
				} catch (ContainerOperationException ex) {
					errors.Add(new ResourceError(kind, ex.Message));
					return null;
				}
			}
			var result = new EngineResources {
				Containers = await Read(ResourceKind.Containers, ListContainersAsync).ConfigureAwait(false),
				Images = await Read(ResourceKind.Images, ListImagesAsync).ConfigureAwait(false),
				Volumes = await Read(ResourceKind.Volumes, ListVolumesAsync).ConfigureAwait(false),
				Networks = await Read(ResourceKind.Networks, ListNetworksAsync).ConfigureAwait(false),
				Facts = await Read(ResourceKind.Facts, GetEngineFactsAsync).ConfigureAwait(false),
				DiskUsage = await Read(ResourceKind.DiskUsage, GetDiskUsageAsync).ConfigureAwait(false),
				Statistics = await Read(ResourceKind.Statistics, GetStatsAsync).ConfigureAwait(false),
			};
			return result with { Errors = errors };
		}

		public async Task<OperationResult> ExecuteAsync(EngineOperation operation, CancellationToken ct)
		{
			if (!Operations.Contains(operation.Kind))
				throw new ContainerOperationException($"{operation.Kind} is not available with {CliName}.");
			string target = operation.Target ?? "";
			switch (operation.Kind) {
				case OperationKind.InspectContainer: return new(await InspectAsync(target, ct).ConfigureAwait(false));
				case OperationKind.RunContainer: return new(await RunAsync(Given(operation.Container, nameof(operation.Container)), ct).ConfigureAwait(false));
				case OperationKind.BuildImage: return new(await BuildAsync(Given(operation.Build, nameof(operation.Build)), ct).ConfigureAwait(false));
				case OperationKind.RunScript: return new(await RunScriptAsync(target, Given(operation.Script, nameof(operation.Script)), operation.Arguments, ct).ConfigureAwait(false));
			}
			await (operation.Kind switch {
				OperationKind.StartEngine => StartSystemAsync(ct),
				OperationKind.StopEngine => StopSystemAsync(ct),
				OperationKind.StartContainer => StartAsync(target, ct),
				OperationKind.StopContainer => StopAsync(target, ct),
				OperationKind.KillContainer => KillAsync(target, ct),
				OperationKind.DeleteContainer => DeleteAsync(target, ct),
				OperationKind.PullImage => PullImageAsync(target, ct),
				OperationKind.DeleteImage => DeleteImageAsync(target, ct),
				OperationKind.CreateVolume => CreateVolumeAsync(target, operation.VolumeSize, ct),
				OperationKind.DeleteVolume => DeleteVolumeAsync(target, ct),
				OperationKind.CreateNetwork => CreateNetworkAsync(target, operation.Subnet, ct),
				OperationKind.DeleteNetwork => DeleteNetworkAsync(target, ct),
				OperationKind.Prune => PruneAsync(operation.Resource ?? ResourceKind.Unknown, ct),
				OperationKind.CopyFolder => CopyToAsync(target, Given(operation.SourceFolder, nameof(operation.SourceFolder)), Given(operation.ContainerFolder, nameof(operation.ContainerFolder)), ct),
				_ => throw new ContainerOperationException($"{operation.Kind} is not known to {CliName}."),
			}).ConfigureAwait(false);
			return new();
		}

		public EngineCommandLine GetCommandLine(EngineCommand command)
		{
			string container = command.Container ?? "";
			return command.Kind switch {
				CommandKind.Shell => ShellCommand(container),
				CommandKind.Logs => LogsCommand(container),
				CommandKind.Exec => ExecCommand(container, command.User),
				CommandKind.Run => CommandLine(RunArguments(Given(command.Specification, nameof(command.Specification)))),
				CommandKind.RunInTerminal => ForegroundRunCommand(Given(command.Specification, nameof(command.Specification)), terminal: true),
				CommandKind.RunAttached => ForegroundRunCommand(Given(command.Specification, nameof(command.Specification)), terminal: false),
				CommandKind.Build => CommandLine(BuildArguments(Given(command.Build, nameof(command.Build)))),
				_ => throw new ContainerOperationException($"{command.Kind} is not known to {CliName}."),
			};
		}

		static T Given<T>(T? value, string name) where T : class => value ?? throw new ContainerOperationException(name + " is missing.");
	}

	/// <summary>The engines this add-in itself knows, as one source: command line tools behind the contract.</summary>
	/// <param name="runtimes">Those there always are; they are only found where their tool is installed, but say what is missing elsewhere.</param>
	/// <param name="find">Looks for more.</param>
	public sealed class CliEngineSource(IReadOnlyList<CliContainerRuntime> runtimes, Func<CancellationToken, Task<IReadOnlyList<CliContainerRuntime>>>? find = null) : IContainerEngineSource
	{
		volatile IReadOnlyList<CliContainerRuntime> found = [];

		CliContainerRuntime Runtime(string engineId) => runtimes.Concat(found).FirstOrDefault(r => r.Engine.Id == engineId)
			?? throw new ContainerOperationException($"There is no container engine '{engineId}'.");

		public async Task<IReadOnlyList<ContainerEngine>> FindEnginesAsync(CancellationToken cancellationToken)
		{
			if (find != null)
				found = await find(cancellationToken).ConfigureAwait(false);
			return runtimes.Where(r => r.IsInstalled).Concat(found).Select(r => r.Engine).ToArray();
		}

		public async Task<EngineState> GetStateAsync(string engineId, CancellationToken cancellationToken)
		{
			if (!runtimes.Concat(found).Any(r => r.Engine.Id == engineId))
				await FindEnginesAsync(cancellationToken).ConfigureAwait(false);
			return await Runtime(engineId).GetStateAsync(cancellationToken).ConfigureAwait(false);
		}

		public Task<EngineResources> ListAsync(string engineId, IReadOnlyList<ResourceKind> kinds, CancellationToken cancellationToken) =>
			Runtime(engineId).ListAsync(kinds, cancellationToken);

		public Task<OperationResult> ExecuteAsync(string engineId, EngineOperation operation, CancellationToken cancellationToken) =>
			Runtime(engineId).ExecuteAsync(operation, cancellationToken);

		public async Task<EngineCommandLine> GetCommandLineAsync(string engineId, EngineCommand command, CancellationToken cancellationToken)
		{
			await Task.CompletedTask;
			return Runtime(engineId).GetCommandLine(command);
		}
	}
}
