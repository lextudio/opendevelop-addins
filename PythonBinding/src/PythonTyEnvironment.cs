// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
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
			sync.pushed = SettingsFor(await sync.ChooseInterpreterAsync(cancellationToken));
			var subscription = await extensibility.Workspaces().SubscribeAsync(sync, cancellationToken);
			return (sync.pushed, subscription);
		}

		async Task<string?> ChooseInterpreterAsync(CancellationToken cancellationToken)
		{
			if (ChooseProject(await extensibility.Workspaces().GetSolutionAsync(cancellationToken)) is { } project) {
				try {
					var chosen = await PythonProjectInterpreter.ForProjectAsync(extensibility, project, cancellationToken);
					if (chosen.Interpreter != null)
						return File.Exists(chosen.Interpreter) ? chosen.Interpreter : null;
				} catch (ArgumentException) {
					// The project is still loading or was removed: the next event tries again.
				}
			}
			string configured = (await PythonSettings.ReadAsync(extensibility, cancellationToken)).Interpreter;
			return configured.Length > 0 && File.Exists(configured) ? Path.GetFullPath(configured) : null;
		}

		async Task RefreshAsync(CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try {
				string settings = SettingsFor(await ChooseInterpreterAsync(cancellationToken));
				if (settings == pushed)
					return;
				await extensibility.Languages().SetLanguageServerSettingsAsync("python", settings, cancellationToken);
				// Only once ty has them, so that a failed push is tried again on the next event.
				pushed = settings;
			} finally {
				gate.Release();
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
