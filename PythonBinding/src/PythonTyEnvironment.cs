// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.PythonBinding
{
	/// <summary>
	/// Keeps ty checking code against the interpreter the code runs with: ty's <c>environment.python</c> setting is the interpreter of
	/// the solution's startup Python project (else its first Python project), else the one Tools > Options > Python names. Without
	/// either, ty finds the environment itself (<c>.venv</c> or <c>VIRTUAL_ENV</c>). ty serves the whole solution with one setting,
	/// so Python projects that name different interpreters are checked against the startup one.
	/// </summary>
	public sealed class PythonTyEnvironment : ISolutionEventsListener
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly SemaphoreSlim gate = new(1, 1);
		string? pushed;
		StatusBarItem? shown;

		/// <summary>The id of the status bar entry that names the interpreter.</summary>
		public const string StatusBarItemId = "PythonBinding.Interpreter";

		PythonTyEnvironment(OpenDevelopExtensibility extensibility) => this.extensibility = extensibility;

		/// <summary>ty's settings for <paramref name="python"/>: <c>{"ty":{"configuration":{"environment":{"python":...}}}}</c>, or <c>{}</c> for none.</summary>
		public static string SettingsFor(string? python) => python == null
			? "{}"
			: new JsonObject { ["ty"] = new JsonObject { ["configuration"] = new JsonObject { ["environment"] = new JsonObject { ["python"] = python } } } }.ToJsonString();

		/// <summary>The project whose interpreter ty uses: the startup project when it is a Python one, else the first Python project.</summary>
		public static string? ChooseProject(SolutionSnapshot? solution)
		{
			if (solution == null)
				return null;
			static bool IsPython(string path) => path.EndsWith(".pyproj", StringComparison.OrdinalIgnoreCase);
			return solution.StartupProjects.FirstOrDefault(IsPython) ?? solution.Projects.Select(p => p.Path).FirstOrDefault(IsPython);
		}

		/// <summary>Starts following the solution; returns the settings ty starts with and the subscription.</summary>
		public static async Task<(string Settings, IDisposable Subscription)> StartAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			var sync = new PythonTyEnvironment(extensibility);
			// Subscribed first, so that no change between the first choice and the subscriptions is missed.
			var solution = await extensibility.Workspaces().SubscribeAsync(sync, cancellationToken);
			var interpreterSetting = await extensibility.Settings().SubscribeAsync(PythonSettings.InterpreterSetting, cancellationToken,
				changed => { _ = sync.RefreshInBackgroundAsync(); });
			var (project, interpreter) = await sync.ChooseInterpreterAsync(cancellationToken);
			string settings = SettingsFor(interpreter);
			await sync.gate.WaitAsync(cancellationToken);
			try {
				// A refresh meanwhile has the newer choice.
				if (sync.pushed == null) {
					sync.pushed = settings;
					await sync.ShowAsync(project, interpreter, cancellationToken);
				}
				settings = sync.pushed;
			} finally {
				sync.gate.Release();
			}
			return (settings, new Subscriptions(solution, interpreterSetting));
		}

		async Task<(string? Project, string? Interpreter)> ChooseInterpreterAsync(CancellationToken cancellationToken)
		{
			string? project = ChooseProject(await extensibility.Workspaces().GetSolutionAsync(cancellationToken));
			if (project != null) {
				try {
					var chosen = await PythonProjectInterpreter.ForProjectAsync(extensibility, project, cancellationToken);
					if (chosen.Interpreter != null)
						return (project, File.Exists(chosen.Interpreter) ? chosen.Interpreter : null);
				} catch (ArgumentException) {
					// The project is still loading or was removed: the next event tries again.
				}
			}
			string configured = (await PythonSettings.ReadAsync(extensibility, cancellationToken)).Interpreter;
			return (project, configured.Length > 0 && File.Exists(configured) ? Path.GetFullPath(configured) : null);
		}

		/// <summary>
		/// The status bar entry for a solution whose Python project is <paramref name="project"/> and whose code ty checks against
		/// <paramref name="interpreter"/> (null: the environment found beside the project); null without a Python project.
		/// </summary>
		public static StatusBarItem? StatusFor(string? project, string? interpreter)
		{
			if (project == null)
				return null;
			string text, tooltip;
			if (interpreter != null) {
				text = "Python: " + EnvironmentName(interpreter);
				tooltip = interpreter;
			} else if (PythonEnvironments.Discover(Path.GetDirectoryName(project)).FirstOrDefault() is { } found) {
				text = "Python: " + found.Name;
				tooltip = found.Python + " (found automatically)";
			} else {
				text = "Python: none";
				tooltip = "No Python interpreter was found";
			}
			return new StatusBarItem(StatusBarItemId, text) {
				Tooltip = tooltip + ". Click to choose the interpreter of " + Path.GetFileName(project) + ".",
				Command = typeof(PythonInterpreterStatusCommand),
			};
		}

		// An environment's folder for its bin/python or Scripts\python.exe, else the interpreter's file name.
		static string EnvironmentName(string interpreter)
		{
			string? folder = Path.GetDirectoryName(interpreter);
			string name = Path.GetFileName(folder ?? "");
			return name is "bin" or "Scripts" && Path.GetFileName(Path.GetDirectoryName(folder)) is { Length: > 0 } environment
				? environment
				: Path.GetFileName(interpreter);
		}

		async Task ShowAsync(string? project, string? interpreter, CancellationToken cancellationToken)
		{
			var item = StatusFor(project, interpreter);
			if (item == shown)
				return;
			if (item != null)
				await extensibility.Shell().SetStatusBarItemAsync(item, cancellationToken);
			else
				await extensibility.Shell().RemoveStatusBarItemAsync(StatusBarItemId, cancellationToken);
			shown = item;
		}

		async Task RefreshAsync(CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try {
				var (project, interpreter) = await ChooseInterpreterAsync(cancellationToken);
				string settings = SettingsFor(interpreter);
				if (settings != pushed) {
					await extensibility.Languages().SetLanguageServerSettingsAsync("python", settings, cancellationToken);
					// Only once ty has them, so that a failed push is tried again on the next event.
					pushed = settings;
				}
				await ShowAsync(project, interpreter, cancellationToken);
			} finally {
				gate.Release();
			}
		}

		// Tools > Options > Python's interpreter changed: ty follows it when no project names one.
		async Task RefreshInBackgroundAsync()
		{
			try {
				await RefreshAsync(CancellationToken.None);
			} catch (Exception ex) when (ex is not OutOfMemoryException) {
				// The next solution event tries again.
			}
		}

		sealed class Subscriptions(params IDisposable[] all) : IDisposable
		{
			public void Dispose()
			{
				foreach (var subscription in all)
					subscription.Dispose();
			}
		}

		public Task OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
		public Task ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
		public Task ProjectAddedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
		public Task ProjectRemovedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
		public Task ProjectChangedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
		public Task StartupProjectsChangedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(cancellationToken);
	}
}
