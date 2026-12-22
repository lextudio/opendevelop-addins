using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// UI-neutral facade the pad and the DevFlow actions share: one snapshot of status, containers and images,
	/// and one change event, so both surfaces always show the same state.
	/// </summary>
	public sealed class ContainerService
	{
		public static ContainerService Default { get; } = new ContainerService(ContainerRuntimeFactory.CreateDefault());

		readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);

		public ContainerService(IContainerRuntime runtime) => Runtime = runtime;

		public IContainerRuntime Runtime { get; }
		public RuntimeStatus Status { get; private set; } = new RuntimeStatus(false, false, null, "Not loaded yet.");
		public IReadOnlyList<ContainerInfo> Containers { get; private set; } = Array.Empty<ContainerInfo>();
		public IReadOnlyList<ImageInfo> Images { get; private set; } = Array.Empty<ImageInfo>();
		public IReadOnlyList<VolumeInfo> Volumes { get; private set; } = Array.Empty<VolumeInfo>();
		public IReadOnlyList<NetworkInfo> Networks { get; private set; } = Array.Empty<NetworkInfo>();
		public IReadOnlyList<DiskUsage> DiskUsage { get; private set; } = Array.Empty<DiskUsage>();
		public string? LastError { get; private set; }
		/// <summary>Why volumes, networks or the disk report could not be read, when containers and images could: an older tool lacks them.</summary>
		public string? ResourceError { get; private set; }

		/// <summary>What the runtime reports about itself and the computer; empty when it does not.</summary>
		public IReadOnlyList<EngineFact> EngineFacts { get; private set; } = Array.Empty<EngineFact>();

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
		public async Task<bool> ExecuteAsync(Func<IContainerRuntime, Task> operation, CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			var ok = true;
			try {
				try {
					await operation(Runtime).ConfigureAwait(false);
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
		public async Task<IReadOnlyList<ContainerStats>> SampleStatsAsync(CancellationToken ct = default)
		{
			if (!Containers.Any(c => c.State == ContainerState.Running))
				return Array.Empty<ContainerStats>();
			try {
				return await Runtime.GetStatsAsync(ct).ConfigureAwait(false);
			} catch (ContainerOperationException) {
				return Array.Empty<ContainerStats>();
			}
		}

		async Task RefreshCoreAsync(CancellationToken ct)
		{
			try {
				Status = await Runtime.GetStatusAsync(ct).ConfigureAwait(false);
				if (Status.Available && Status.ServiceRunning) {
					Containers = await Runtime.ListContainersAsync(ct).ConfigureAwait(false);
					Images = await Runtime.ListImagesAsync(ct).ConfigureAwait(false);
					ResourceError = null;
					Volumes = await ResourceAsync(Runtime.ListVolumesAsync, ct).ConfigureAwait(false);
					Networks = await ResourceAsync(Runtime.ListNetworksAsync, ct).ConfigureAwait(false);
					if (IncludeEngine) {
						EngineFacts = await Runtime.GetEngineFactsAsync(ct).ConfigureAwait(false);
						DiskUsage = await ResourceAsync(Runtime.GetDiskUsageAsync, ct).ConfigureAwait(false);
					}
				} else {
					Containers = Array.Empty<ContainerInfo>();
					Images = Array.Empty<ImageInfo>();
					ResourceError = null;
					Volumes = Array.Empty<VolumeInfo>();
					Networks = Array.Empty<NetworkInfo>();
					DiskUsage = Array.Empty<DiskUsage>();
					EngineFacts = Array.Empty<EngineFact>();
				}
			} catch (ContainerOperationException ex) {
				LastError = ex.Message;
			}
		}

		async Task<IReadOnlyList<T>> ResourceAsync<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> list, CancellationToken ct)
		{
			try {
				return await list(ct).ConfigureAwait(false);
			} catch (ContainerOperationException ex) {
				ResourceError ??= ex.Message;
				return Array.Empty<T>();
			}
		}
	}
}
