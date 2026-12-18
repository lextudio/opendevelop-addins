// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.PythonBinding
{
	/// <summary>
	/// Keeps ty checking code against the interpreter the code runs with: ty's <c>environment.python</c> setting for each Python
	/// project's folder is that project's interpreter, else the one Tools > Options > Python names; for files outside every Python
	/// project it is the interpreter of the startup Python project (else the first one). Without either, ty finds the environment
	/// itself (<c>.venv</c> or <c>VIRTUAL_ENV</c>). The IDE makes each project folder a workspace folder of ty (the settings'
	/// <c>$folders</c>), and ty configures each workspace folder alone. The status bar names the interpreter of the project of the
	/// Python file last shown in front, else of the startup one.
	/// </summary>
	public sealed class PythonTyEnvironment : ISolutionEventsListener, IDocumentEventsListener
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly SemaphoreSlim gate = new(1, 1);
		string? pushed;
		string? activeFile;
		StatusBarItem? shown;

		/// <summary>The Python project the status bar entry names now, whose interpreter a click on it chooses; null for none.</summary>
		public static string? StatusProject { get; private set; }

		/// <summary>
		/// The Python project of <paramref name="file"/>: of <paramref name="projects"/>, the one with the innermost folder that holds
		/// it; null for none.
		/// </summary>
		public static string? ProjectFor(string? file, IEnumerable<string> projects)
		{
			if (file == null)
				return null;
			var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			string full = Path.GetFullPath(file);
			return projects.Where(IsPython)
				.Select(project => (Project: project, Folder: Path.GetDirectoryName(Path.GetFullPath(project))))
				.Where(entry => entry.Folder != null && full.StartsWith(Path.TrimEndingDirectorySeparator(entry.Folder) + Path.DirectorySeparatorChar, comparison))
				.OrderByDescending(entry => entry.Folder!.Length)
				.Select(entry => entry.Project)
				.FirstOrDefault();
		}

		/// <summary>The Python logo the IDE ships, drawn before the status bar entry's text.</summary>
		public static readonly ImageMoniker PythonLogo = ImageMoniker.Custom("Icons.16x16.PythonLogo");

		/// <summary>The id of the status bar entry that names the interpreter.</summary>
		public const string StatusBarItemId = "PythonBinding.Interpreter";

		PythonTyEnvironment(OpenDevelopExtensibility extensibility) => this.extensibility = extensibility;

		/// <summary>ty's settings for <paramref name="python"/>: <c>{"ty":{"configuration":{"environment":{"python":...}}}}</c>, or <c>{}</c> for none.</summary>
		public static string SettingsFor(string? python) => Settings(python).ToJsonString();

		/// <summary>
		/// ty's settings for <paramref name="python"/>, with the settings of each folder in <paramref name="folders"/> (a project
		/// folder and its interpreter, null for the one ty finds itself) under <c>$folders</c>.
		/// </summary>
		public static string SettingsFor(string? python, IReadOnlyDictionary<string, string?> folders)
		{
			var settings = Settings(python);
			if (folders.Count > 0) {
				var all = new JsonObject();
				foreach (var (folder, interpreter) in folders)
					all[folder] = Settings(interpreter);
				settings["$folders"] = all;
			}
			return settings.ToJsonString();
		}

		static JsonObject Settings(string? python) => python == null
			? new JsonObject()
			: new JsonObject { ["ty"] = new JsonObject { ["configuration"] = new JsonObject { ["environment"] = new JsonObject { ["python"] = python } } } };

		static bool IsPython(string path) => path.EndsWith(".pyproj", StringComparison.OrdinalIgnoreCase);

		/// <summary>The project whose interpreter ty uses: the startup project when it is a Python one, else the first Python project.</summary>
		public static string? ChooseProject(SolutionSnapshot? solution)
		{
			if (solution == null)
				return null;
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
			var documents = await extensibility.Documents().SubscribeAsync(sync, PythonLanguage.PathPattern, cancellationToken);
			var (project, interpreter, settings) = await sync.ChooseInterpreterAsync(cancellationToken);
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
			return (settings, new Subscriptions(solution, interpreterSetting, documents));
		}

		/// <summary>The project the status bar names, its interpreter, and ty's settings for the whole solution.</summary>
		async Task<(string? Project, string? Interpreter, string Settings)> ChooseInterpreterAsync(CancellationToken cancellationToken)
		{
			var solution = await extensibility.Workspaces().GetSolutionAsync(cancellationToken);
			string configured = (await PythonSettings.ReadAsync(extensibility, cancellationToken)).Interpreter;
			string? fallback = configured.Length > 0 && File.Exists(configured) ? Path.GetFullPath(configured) : null;
			string? project = ChooseProject(solution);
			string? interpreter = project == null ? fallback : await InterpreterOfAsync(project, fallback, cancellationToken);
			var folders = new Dictionary<string, string?>(StringComparer.Ordinal);
			var projects = solution?.Projects.Select(p => p.Path).Where(IsPython).ToArray() ?? [];
			foreach (string other in projects) {
				if (Path.GetDirectoryName(Path.GetFullPath(other)) is { } folder)
					folders[folder] = other == project ? interpreter : await InterpreterOfAsync(other, fallback, cancellationToken);
			}
			string settings = SettingsFor(interpreter, folders);
			// The status bar follows the file in front when it belongs to another Python project.
			if (ProjectFor(activeFile, projects) is { } active && active != project
				&& folders.TryGetValue(Path.GetDirectoryName(Path.GetFullPath(active))!, out var activeInterpreter))
				return (active, activeInterpreter, settings);
			return (project, interpreter, settings);
		}

		/// <summary>The interpreter <paramref name="project"/> names (null when it is missing), else <paramref name="fallback"/>.</summary>
		async Task<string?> InterpreterOfAsync(string project, string? fallback, CancellationToken cancellationToken)
		{
			try {
				var chosen = await PythonProjectInterpreter.ForProjectAsync(extensibility, project, cancellationToken);
				if (chosen.Interpreter != null)
					return File.Exists(chosen.Interpreter) ? chosen.Interpreter : null;
			} catch (ArgumentException) {
				// The project is still loading or was removed: the next event tries again.
			}
			return fallback;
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
				text = EnvironmentName(interpreter) + VersionSuffix(EnvironmentVersion(interpreter));
				tooltip = interpreter;
			} else if (PythonEnvironments.Discover(Path.GetDirectoryName(project)).FirstOrDefault() is { } found) {
				text = found.Name + VersionSuffix(found.Version);
				tooltip = found.Python + " (found automatically)";
			} else {
				text = "No interpreter";
				tooltip = "No Python interpreter was found";
			}
			return new StatusBarItem(StatusBarItemId, text) {
				Tooltip = tooltip + ". Click to choose the interpreter of " + Path.GetFileName(project) + ".",
				Command = typeof(PythonInterpreterStatusCommand),
				// The logo says it is Python, so the text is just the environment.
				Icon = PythonLogo,
			};
		}

		static string VersionSuffix(string? version) => version != null ? " (" + version + ")" : "";

		// The version an environment's files give, for an interpreter in its bin or Scripts folder; null otherwise.
		static string? EnvironmentVersion(string interpreter)
		{
			string? folder = Path.GetDirectoryName(interpreter);
			return Path.GetFileName(folder) is "bin" or "Scripts" && Path.GetDirectoryName(folder) is { } prefix
				&& (File.Exists(Path.Combine(prefix, "pyvenv.cfg")) || Directory.Exists(Path.Combine(prefix, "conda-meta")))
				? PythonEnvironments.VersionOf(prefix)
				: null;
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
			StatusProject = project;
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
				var (project, interpreter, settings) = await ChooseInterpreterAsync(cancellationToken);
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

		// A Python file came to the front: the status bar names its project's interpreter.
		public Task ShownAsync(DocumentEventArgs e, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(e.FilePath) || e.FilePath == activeFile)
				return Task.CompletedTask;
			activeFile = e.FilePath;
			return RefreshAsync(cancellationToken);
		}
	}
}
