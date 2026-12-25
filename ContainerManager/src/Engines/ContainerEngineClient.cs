using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// One engine as the windows, F5, CodeLens and Chat use it: the contract with a method for each operation. Whatever goes wrong in the
	/// engine, which may be another process, is a <see cref="ContainerOperationException"/>.
	/// </summary>
	/// <param name="timeout">How long the engine may take to say how it is. Starting the session of WSL containers is part of that.</param>
	public sealed class ContainerEngineClient(IContainerEngineSource source, ContainerEngine engine, TimeSpan? timeout = null)
	{
		static readonly TimeSpan stateTimeout = TimeSpan.FromMinutes(1);

		public ContainerEngineClient(CliContainerRuntime runtime) : this(new CliEngineSource([runtime]), runtime.Engine) { }

		static readonly CliContainerRuntime ofThisSystem = OperatingSystem.IsWindows()
			? new WslcRuntime(WslcCliLocator.Locate, new ProcessCommandRunner(), new WslcSdkBinding())
			: new AppleContainerRuntime();

		/// <summary>Every engine this add-in knows itself.</summary>
		public static IContainerEngineSource BuiltIn { get; } = new CliEngineSource([ofThisSystem], DockerEngineFinder.CreateDefault().FindAsync);

		/// <summary>The engine without a choice where none is found: WSL containers on Windows, on macOS Apple's container tool. It says what to install.</summary>
		public static ContainerEngineClient CreateDefault() => OperatingSystem.IsLinux()
			? new(new EngineSelection.MissingEngine("No container engine was found. Install Docker or Podman, then refresh."), new("opendevelop.none", "Container engine", "docker"))
			: new(BuiltIn, ofThisSystem.Engine);

		public ContainerEngine Engine => engine;

		public async Task<EngineState> GetStateAsync(CancellationToken ct = default)
		{
			var time = timeout ?? stateTimeout;
			using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
			limit.CancelAfter(time);
			try {
				return await Ask(() => source.GetStateAsync(engine.Id, limit.Token).WaitAsync(limit.Token)).ConfigureAwait(false);
			} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
				throw new ContainerOperationException($"{engine.Name} did not answer in {time.TotalSeconds:0.##} seconds.");
			}
		}

		public Task<EngineResources> ListAsync(IReadOnlyList<ResourceKind> kinds, CancellationToken ct = default) => Ask(() => source.ListAsync(engine.Id, kinds, ct));

		/// <summary>One kind of resource; its failure is an exception.</summary>
		public async Task<IReadOnlyList<T>> ListAsync<T>(ResourceKind kind, Func<EngineResources, IReadOnlyList<T>?> list, CancellationToken ct = default)
		{
			var resources = await ListAsync([kind], ct).ConfigureAwait(false);
			return list(resources) ?? (resources.Errors.Count > 0 ? throw new ContainerOperationException(resources.Errors[0].Message) : []);
		}

		public async Task<string> ExecuteAsync(EngineOperation operation, CancellationToken ct = default) =>
			(await Ask(() => source.ExecuteAsync(engine.Id, operation, ct)).ConfigureAwait(false)).Text;

		public Task<EngineCommandLine> GetCommandLineAsync(EngineCommand command, CancellationToken ct = default) =>
			Ask(() => source.GetCommandLineAsync(engine.Id, command, ct));

		public Task StartSystemAsync(CancellationToken ct = default) => ExecuteAsync(new(OperationKind.StartEngine), ct);
		public Task StopSystemAsync(CancellationToken ct = default) => ExecuteAsync(new(OperationKind.StopEngine), ct);
		public Task StartAsync(string id, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.StartContainer, id), ct);
		public Task StopAsync(string id, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.StopContainer, id), ct);
		public Task KillAsync(string id, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.KillContainer, id), ct);
		public Task DeleteAsync(string id, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.DeleteContainer, id), ct);
		public Task<string> InspectAsync(string id, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.InspectContainer, id), ct);
		public Task PullImageAsync(string reference, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.PullImage, reference), ct);
		public Task DeleteImageAsync(string reference, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.DeleteImage, reference), ct);
		public Task CreateVolumeAsync(string name, string? size, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.CreateVolume, name) { VolumeSize = size }, ct);
		public Task DeleteVolumeAsync(string name, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.DeleteVolume, name), ct);
		public Task CreateNetworkAsync(string name, string? subnet, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.CreateNetwork, name) { Subnet = subnet }, ct);
		public Task DeleteNetworkAsync(string name, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.DeleteNetwork, name), ct);
		public Task PruneAsync(ResourceKind kind, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.Prune) { Resource = kind }, ct);
		/// <summary>Runs a container in the background and returns its id.</summary>
		public Task<string> RunAsync(ContainerSpecification container, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.RunContainer) { Container = container }, ct);
		public Task<string> BuildAsync(ImageBuild build, CancellationToken ct = default) => ExecuteAsync(new(OperationKind.BuildImage) { Build = build }, ct);
		/// <summary>Runs a script with the container's <c>sh</c> and returns what it printed.</summary>
		public Task<string> RunScriptAsync(string id, string script, IReadOnlyList<string> arguments, CancellationToken ct = default) =>
			ExecuteAsync(new(OperationKind.RunScript, id) { Script = script, Arguments = arguments }, ct);
		/// <summary>Copies a folder of this computer into a running container, as <paramref name="target"/>, which must not be there yet.</summary>
		public Task CopyToAsync(string id, string folder, string target, CancellationToken ct = default) =>
			ExecuteAsync(new(OperationKind.CopyFolder, id) { SourceFolder = folder, ContainerFolder = target }, ct);

		/// <summary>"container run -d alpine": what a form will run, as the user would type it.</summary>
		public async Task<string> PreviewAsync(ContainerSpecification container) =>
			engine.ToolName + " " + string.Join(' ', (await GetCommandLineAsync(new(CommandKind.Run) { Specification = container }).ConfigureAwait(false)).Arguments);

		static async Task<T> Ask<T>(Func<Task<T>> call)
		{
			try {
				return await call().ConfigureAwait(false);
			} catch (Exception ex) when (ex is not (ContainerOperationException or OperationCanceledException)) {
				throw new ContainerOperationException(ex.Message);
			}
		}
	}
}
