using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// UI-neutral facade the pad and the DevFlow actions share: one snapshot of status, containers and images,
	/// and one change event, so both surfaces always show the same state.
	/// </summary>
	public sealed class ContainerService
	{
		public static ContainerService Default { get; } = new ContainerService(ContainerEngineClient.CreateDefault());

		static readonly ResourceKind[] lists = [ResourceKind.Containers, ResourceKind.Images, ResourceKind.Volumes, ResourceKind.Networks];

		readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);

		public ContainerService(ContainerEngineClient engine) => Engine = engine;

		public ContainerEngineClient Engine { get; }
		/// <summary>Unknown until the first refresh.</summary>
		public EngineState State { get; private set; } = new EngineState(EngineStatus.Unknown, "Not loaded yet.", [], []);
		/// <summary>Whether the engine is on this computer, running or not.</summary>
		public bool Available => State.Status is EngineStatus.Running or EngineStatus.Stopped;
		public bool ServiceRunning => State.Status == EngineStatus.Running;
		public IReadOnlyList<ContainerResource> Containers { get; private set; } = [];
		public IReadOnlyList<ImageResource> Images { get; private set; } = [];
		public IReadOnlyList<VolumeResource> Volumes { get; private set; } = [];
		public IReadOnlyList<NetworkResource> Networks { get; private set; } = [];
		public IReadOnlyList<DiskUsageLine> DiskUsage { get; private set; } = [];
		public string? LastError { get; private set; }
		/// <summary>Why volumes, networks or the disk report could not be read, when containers and images could: an older tool lacks them.</summary>
		public string? ResourceError { get; private set; }

		/// <summary>What the runtime reports about itself and the computer; empty when it does not.</summary>
		public IReadOnlyList<EngineProperty> EngineFacts { get; private set; } = [];

		/// <summary>Whether refreshes also read the engine's facts and disk usage, which takes the tool longer than its lists.</summary>
		public bool IncludeEngine { get; set; }

		/// <summary>Raised after every refresh or operation, on whichever thread finished it.</summary>
		public event EventHandler? Changed;

		public async Task RefreshAsync(CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				await RefreshCoreAsync(ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>Runs one operation, records its failure in <see cref="LastError"/>, then refreshes. Returns success.</summary>
		public async Task<bool> ExecuteAsync(Func<ContainerEngineClient, Task> operation, CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			var ok = true;
			try {
				try {
					await operation(Engine).ConfigureAwait(false);
					LastError = null;
				} catch (ContainerOperationException ex) {
					LastError = ex.Message;
					ok = false;
				}
				await RefreshCoreAsync(ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
			return ok;
		}

		/// <summary>
		/// One sample of every running container's CPU and memory. It does not wait for a running operation: a pull may take
		/// minutes. Empty when nothing runs or the tool cannot measure.
		/// </summary>
		public async Task<IReadOnlyList<StatisticsSample>> SampleStatsAsync(CancellationToken ct = default)
		{
			if (!Containers.Any(c => c.Status == ContainerStatus.Running))
				return [];
			try {
				return await Engine.ListAsync(ResourceKind.Statistics, r => r.Statistics, ct).ConfigureAwait(false);
			} catch (ContainerOperationException) {
				return [];
			}
		}

		async Task RefreshCoreAsync(CancellationToken ct)
		{
			try {
				State = await Engine.GetStateAsync(ct).ConfigureAwait(false);
				if (!ServiceRunning) {
					Containers = [];
					Images = [];
					ResourceError = null;
					Volumes = [];
					Networks = [];
					DiskUsage = [];
					EngineFacts = [];
					return;
				}
				var kinds = (IncludeEngine ? [.. lists, ResourceKind.Facts, ResourceKind.DiskUsage] : lists).Where(State.Resources.Contains).ToArray();
				var read = await Engine.ListAsync(kinds, ct).ConfigureAwait(false);
				bool Failed(ResourceKind kind) => read.Errors.Any(e => e.Kind == kind);
				// Without its containers or images the snapshot is of no use, so the one before stays.
				if (read.Errors.FirstOrDefault(e => e.Kind is ResourceKind.Containers or ResourceKind.Images) is { } error)
					LastError = error.Message;
				if (!Failed(ResourceKind.Containers))
					Containers = read.Containers ?? [];
				if (!Failed(ResourceKind.Images))
					Images = read.Images ?? [];
				Volumes = read.Volumes ?? [];
				Networks = read.Networks ?? [];
				if (IncludeEngine) {
					EngineFacts = read.Facts ?? [];
					DiskUsage = read.DiskUsage ?? [];
				}
				ResourceError = read.Errors.FirstOrDefault(e => e.Kind is not (ResourceKind.Containers or ResourceKind.Images))?.Message;
			} catch (ContainerOperationException ex) {
				LastError = ex.Message;
			}
		}
	}
}
