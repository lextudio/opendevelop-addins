using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Connects <see cref="EngineSelection"/> to the IDE: its settings, and the solution or folder that is open.</summary>
	static class ContainerEngines
	{
		/// <summary>The user's choices of engines, as <see cref="EngineSelection"/> writes them. Not an option: the Containers windows change it.</summary>
		static readonly Setting<string> choices = Setting.String("ICSharpCode.ContainerManager.Engines", "Container engines", "");

		static readonly System.Diagnostics.TraceSource log = ExtensionLog.For(typeof(ContainerEngines).Assembly);

		static readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>Completed when the engine to use at first is known. Nothing asks an engine before.</summary>
		public static Task Ready => ready.Task;

		static EngineSelection? Selection { get; set; }

		/// <summary>Null when the extension could not start following the IDE.</summary>
		public static async Task<EngineSelection?> GetSelectionAsync()
		{
			await Ready.ConfigureAwait(false);
			return Selection;
		}

		/// <summary>The engine of this solution is in use after this, also when its opening was not told yet.</summary>
		public static async Task UseForAsync(string? solution, CancellationToken cancellationToken)
		{
			await Ready.WaitAsync(cancellationToken).ConfigureAwait(false);
			if (solution != null && Selection != null)
				await Selection.UseForAsync(solution, cancellationToken).ConfigureAwait(false);
		}

		public static async Task InitializeAsync(OpenDevelopExtensibility extensibility, ContainerService service, CancellationToken cancellationToken)
		{
			try {
				var added = new AddedEngineFinder(async ct => ContainerSettings.Read(await extensibility.Settings().ReadEffectiveValueAsync(ContainerSettings.AddedEngines, ct).ConfigureAwait(false)),
					AddedEngineFinder.Locate, environment => new ProcessCommandRunner(environment));
				var selection = new EngineSelection(service, [ContainerEngineClient.BuiltIn, new CliEngineSource([], added.FindAsync)],
					ct => extensibility.Settings().ReadEffectiveValueAsync(choices, ct),
					(text, ct) => extensibility.Settings().WriteValueAsync(choices, text, ct),
					text => log.Warn(text));
				Selection = selection;
				var workspaces = extensibility.Workspaces();
				var follower = new WorkspaceFollower(selection);
				// It is told of a folder that is open already, but not of a solution.
				await workspaces.SubscribeAsync(follower, cancellationToken).ConfigureAwait(false);
				await selection.UseForAsync(follower.Workspace ?? (await workspaces.GetSolutionAsync(cancellationToken).ConfigureAwait(false))?.Path, cancellationToken).ConfigureAwait(false);
			} finally {
				ready.TrySetResult();
			}
			// The first value is the one that was read above.
			bool first = true;
			await extensibility.Settings().SubscribeAsync(ContainerSettings.AddedEngines, cancellationToken, engines => {
				if (!first)
					_ = FindAgainAsync(service);
				first = false;
			}).ConfigureAwait(false);
		}

		/// <summary>After a change of the options. The engine in use may be another program now under the same name.</summary>
		static async Task FindAgainAsync(ContainerService service)
		{
			try {
				await Selection!.FindAsync(CancellationToken.None).ConfigureAwait(false);
				await service.RefreshAsync().ConfigureAwait(false);
			} catch (Exception ex) {
				log.Warn("The added container engines could not be used: " + ex.Message);
			}
		}

		sealed class WorkspaceFollower(EngineSelection selection) : ISolutionEventsListener
		{
			public string? Workspace { get; private set; }

			public Task OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => UseAsync(e.SolutionPath, cancellationToken);
			public Task FolderOpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => UseAsync(e.SolutionPath, cancellationToken);
			// With nothing open the engine stays: its windows are in use without a solution too, and the next one brings its own choice.

			Task UseAsync(string path, CancellationToken cancellationToken)
			{
				Workspace = path;
				return selection.UseForAsync(path, cancellationToken);
			}
		}
	}
}
