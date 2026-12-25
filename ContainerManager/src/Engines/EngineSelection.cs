using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// The container engines there are, and the one in use. The user's choice is kept for the open solution, and the last one made counts for
	/// solutions without their own. Without any, it is the engine that ranks first here. A chosen engine that is gone stays chosen and says so:
	/// another one would show other containers under the same names.
	/// </summary>
	public sealed class EngineSelection
	{
		static readonly TimeSpan findTimeout = TimeSpan.FromSeconds(10);

		readonly ContainerService service;
		readonly IReadOnlyList<IContainerEngineSource> sources;
		readonly Func<CancellationToken, Task<string>> read;
		readonly Func<string, CancellationToken, Task> write;
		readonly Action<string> log;
		readonly TimeSpan timeout;
		readonly SemaphoreSlim gate = new(1, 1);
		volatile IReadOnlyList<ContainerEngineClient> found = [];
		string? workspace;
		bool used;

		/// <param name="sources">When two know an engine by the same id, the first one has it.</param>
		/// <param name="read">The choices as <paramref name="write"/> was given them; empty when there are none.</param>
		public EngineSelection(ContainerService service, IReadOnlyList<IContainerEngineSource> sources, Func<CancellationToken, Task<string>> read,
			Func<string, CancellationToken, Task> write, Action<string> log, TimeSpan? timeout = null)
		{
			this.service = service;
			this.sources = sources;
			this.read = read;
			this.write = write;
			this.log = log;
			this.timeout = timeout ?? findTimeout;
		}

		/// <summary>The engines that were found, the first in rank first.</summary>
		public IReadOnlyList<ContainerEngine> Engines => found.Select(c => c.Engine).ToArray();

		/// <summary>Raised when <see cref="Engines"/> were looked for again.</summary>
		public event EventHandler? Changed;

		/// <summary>Looks for the engines again, for one that was installed or chosen in its own program since.</summary>
		public async Task FindAsync(CancellationToken ct)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				await FindCoreAsync(ct).ConfigureAwait(false);
				await UseChoiceAsync(ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>Uses the engine that was chosen for this solution or folder; null when none is open.</summary>
		public async Task UseForAsync(string? workspace, CancellationToken ct)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			bool first = !used;
			try {
				if (!first && this.workspace == workspace)
					return;
				this.workspace = workspace;
				if (first)
					await FindCoreAsync(ct).ConfigureAwait(false);
				await UseChoiceAsync(ct).ConfigureAwait(false);
				used = true;
			} finally {
				gate.Release();
			}
			if (first)
				Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>The user's choice, for the open solution and for those without one.</summary>
		public async Task ChooseAsync(ContainerEngine engine, CancellationToken ct)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				var choices = await ReadAsync(ct).ConfigureAwait(false);
				choices.Last = engine;
				if (workspace != null)
					choices.Solutions[workspace] = engine;
				await write(JsonSerializer.Serialize(choices), ct).ConfigureAwait(false);
				Use(engine);
			} finally {
				gate.Release();
			}
		}

		async Task FindCoreAsync(CancellationToken ct)
		{
			var all = await Task.WhenAll(sources.Select(s => FindAsync(s, ct))).ConfigureAwait(false);
			var result = new List<ContainerEngineClient>();
			foreach (var client in all.SelectMany(c => c)) {
				if (result.Any(r => r.Engine.Id == client.Engine.Id))
					log($"Two container engines have the id '{client.Engine.Id}'. '{client.Engine.Name}' is left out.");
				else
					result.Add(client);
			}
			found = result.OrderByDescending(c => c.Engine.Priority).ToArray();
		}

		async Task<IReadOnlyList<ContainerEngineClient>> FindAsync(IContainerEngineSource source, CancellationToken ct)
		{
			using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
			limit.CancelAfter(timeout);
			try {
				var engines = await source.FindEnginesAsync(limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
				return engines.Select(e => new ContainerEngineClient(source, e)).ToArray();
			} catch (Exception ex) when (!ct.IsCancellationRequested) {
				log("Container engines could not be looked for: " + (ex is OperationCanceledException ? $"no answer in {timeout.TotalSeconds} seconds." : ex.Message));
				return [];
			}
		}

		async Task UseChoiceAsync(CancellationToken ct)
		{
			var choices = await ReadAsync(ct).ConfigureAwait(false);
			if ((workspace != null && choices.Solutions.TryGetValue(workspace, out var engine) ? engine : choices.Last) is { } chosen)
				Use(chosen);
			else if (found.Count > 0)
				Use(found[0].Engine);
		}

		void Use(ContainerEngine engine)
		{
			var client = found.FirstOrDefault(c => c.Engine.Id == engine.Id) ?? new ContainerEngineClient(new MissingEngine($"{engine.Name} is not on this computer now. Install or start it and refresh, or choose another container engine."), engine);
			service.Use(client);
		}

		async Task<Choices> ReadAsync(CancellationToken ct)
		{
			try {
				return await read(ct).ConfigureAwait(false) is { Length: > 0 } text && JsonSerializer.Deserialize<Choices>(text) is { } choices ? choices : new();
			} catch (JsonException) {
				return new();
			}
		}

		sealed class Choices
		{
			public ContainerEngine? Last { get; set; }
			public Dictionary<string, ContainerEngine> Solutions { get; set; } = [];
		}

		/// <summary>Stands for an engine that is not there, and says so.</summary>
		internal sealed class MissingEngine(string message) : IContainerEngineSource
		{
			public Task<IReadOnlyList<ContainerEngine>> FindEnginesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ContainerEngine>>([]);
			public Task<EngineState> GetStateAsync(string engineId, CancellationToken cancellationToken) => Task.FromResult(new EngineState(EngineStatus.Unavailable, message, [], []));
			public Task<EngineResources> ListAsync(string engineId, IReadOnlyList<ResourceKind> kinds, CancellationToken cancellationToken) => throw new ContainerOperationException(message);
			public Task<OperationResult> ExecuteAsync(string engineId, EngineOperation operation, CancellationToken cancellationToken) => throw new ContainerOperationException(message);
			public Task<EngineCommandLine> GetCommandLineAsync(string engineId, EngineCommand command, CancellationToken cancellationToken) => throw new ContainerOperationException(message);
		}
	}
}
