// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Views;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.PythonBinding
{
	/// <summary>What restoring a project's packages does with the Tools &gt; Options &gt; Python setting.</summary>
	public enum PackageRestoreDecision
	{
		/// <summary>Restore now.</summary>
		Restore,
		/// <summary>Leave the packages alone.</summary>
		Skip,
		/// <summary>Ask the user first, and remember the answer in the setting.</summary>
		Ask,
	}

	/// <summary>The programs that install a Python project's packages, from the files in its folder.</summary>
	public static class PackageRestorePlan
	{
		/// <summary>The variable uv reads for the environment <c>uv sync</c> fills instead of the project's <c>.venv</c>.</summary>
		public const string UvProjectEnvironment = "UV_PROJECT_ENVIRONMENT";

		/// <summary>What the setting's value means; anything unknown is the default, <see cref="PythonSettings.RestoreAsk"/>.</summary>
		public static PackageRestoreDecision Decide(string? setting) => setting switch {
			PythonSettings.RestoreOn => PackageRestoreDecision.Restore,
			PythonSettings.RestoreOff => PackageRestoreDecision.Skip,
			_ => PackageRestoreDecision.Ask,
		};

		/// <summary>
		/// The file the packages come from: <c>uv.lock</c> when uv is installed, else a <c>pyproject.toml</c> that declares a project
		/// (a <c>[project]</c> table; one that only configures tools has nothing to install), else <c>requirements.txt</c>; null for none.
		/// </summary>
		public static string? ManifestIn(string folder, bool hasUv)
		{
			if (hasUv && File.Exists(Path.Combine(folder, "uv.lock")))
				return "uv.lock";
			string pyproject = Path.Combine(folder, "pyproject.toml");
			if (File.Exists(pyproject) && DeclaresProject(File.ReadAllText(pyproject)))
				return "pyproject.toml";
			if (File.Exists(Path.Combine(folder, "requirements.txt")))
				return "requirements.txt";
			return null;
		}

		/// <summary>Whether a pyproject.toml has a <c>[project]</c> table.</summary>
		public static bool DeclaresProject(string pyproject) => Regex.IsMatch(pyproject, @"^\s*\[project\]\s*(#.*)?$", RegexOptions.Multiline);

		/// <summary>
		/// Whether installing from <paramref name="manifest"/> needs a virtual environment first: <c>uv sync</c> makes the project's
		/// <c>.venv</c> itself; pip would otherwise install into whatever Python it is given.
		/// </summary>
		public static bool NeedsEnvironment(string manifest) => manifest != "uv.lock";

		/// <summary>
		/// The program that installs the packages of <paramref name="manifest"/> in <paramref name="folder"/>:
		/// <list type="bullet">
		/// <item><c>uv.lock</c>: <c>uv sync</c>, into <paramref name="environment"/> when the project uses a virtual environment of its own
		/// choosing (<see cref="UvProjectEnvironment"/>), else into the project's <c>.venv</c>.</item>
		/// <item><c>pyproject.toml</c>: the project itself, editable: <c>uv pip install --python python -e folder</c>, or <c>python -m pip
		/// install -e folder</c> without uv.</item>
		/// <item><c>requirements.txt</c>: <c>uv pip install --python python -r file</c>, or <c>python -m pip install -r file</c>.</item>
		/// </list>
		/// </summary>
		/// <param name="python">The virtual environment's interpreter; needed unless the manifest is <c>uv.lock</c>.</param>
		/// <param name="environment">That environment's folder (the one with <c>pyvenv.cfg</c>), or null.</param>
		public static EnvironmentStep StepFor(string manifest, string folder, string? python, string? environment, string? uv)
		{
			string description = "Installing the packages of " + manifest;
			if (manifest == "uv.lock") {
				if (uv == null)
					throw new ArgumentException("uv.lock needs uv.", nameof(uv));
				var variables = new Dictionary<string, string>();
				if (environment != null)
					variables[UvProjectEnvironment] = environment;
				return new EnvironmentStep(description, uv, ["sync"]) { Environment = variables };
			}
			if (python == null)
				throw new ArgumentException(manifest + " needs the environment's interpreter.", nameof(python));
			string[] install = manifest == "pyproject.toml" ? ["-e", folder] : ["-r", Path.Combine(folder, manifest)];
			return uv != null
				? new EnvironmentStep(description, uv, ["pip", "install", "--python", python, .. install])
				: new EnvironmentStep(description, python, ["-m", "pip", "install", .. install]);
		}

		/// <summary>
		/// The virtual environment <paramref name="python"/> belongs to: the folder holding <c>pyvenv.cfg</c> beside it or one level up
		/// (<c>bin</c>/<c>Scripts</c>); null for an interpreter that is no virtual environment, where packages must not go.
		/// </summary>
		public static string? EnvironmentOf(string python)
		{
			string? beside = Path.GetDirectoryName(Path.GetFullPath(python));
			foreach (string? folder in new[] { beside, beside != null ? Path.GetDirectoryName(beside) : null })
				if (folder != null && File.Exists(Path.Combine(folder, "pyvenv.cfg")))
					return folder;
			return null;
		}
	}

	/// <summary>
	/// Restores the packages of each Python project that opens, and of a folder opened as a workspace (File &gt; Open &gt; Folder), when
	/// Tools &gt; Options &gt; Python says so (off by default). With the default, the first Python project or folder with packages to
	/// install asks whether to turn it on, and the answer becomes the setting.
	/// </summary>
	/// <remarks>
	/// This runs here rather than in the Python SDK's <c>Restore</c> target on purpose: the IDE runs MSBuild's restore of every project
	/// in the background whenever a project opens or changes, and a <c>dotnet restore</c> of a solution would install Python packages as a
	/// side effect, so the target could not honour the setting or ask first. The target stays empty.
	/// </remarks>
	[Contribution]
	public sealed class RestorePythonPackagesCommand : Command, ISolutionEventsListener
	{
		/// <summary>The Output pad category the installs write to.</summary>
		public const string OutputName = "Python Packages";

		readonly SemaphoreSlim gate = new(1, 1);
		readonly HashSet<string> restored = new(StringComparer.OrdinalIgnoreCase);
		CancellationTokenSource solution = new();
		IDisposable? subscription;
		readonly object writeLock = new();
		Task writes = Task.CompletedTask;
		OutputChannel? output;
		bool askedThisSession;

		public override CommandConfiguration CommandConfiguration => new("Restore Python packages on open") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			subscription ??= await Extensibility.Workspaces().SubscribeAsync(this, cancellationToken);
			// A solution the IDE opened before this subscription.
			StartForSolution(null);
		}

		public Task OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken)
		{
			StartForSolution(null);
			return Task.CompletedTask;
		}

		public Task ProjectAddedAsync(SolutionEventArgs e, CancellationToken cancellationToken)
		{
			if (e.ProjectPath != null)
				StartForSolution(e.ProjectPath);
			return Task.CompletedTask;
		}

		/// <summary>A folder workspace (File &gt; Open &gt; Folder) restores like a project, from the files at its root.</summary>
		public Task FolderOpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken)
		{
			string root = e.SolutionPath;
			InBackground(token => RestoreAsync(root, isFolder: true, token));
			return Task.CompletedTask;
		}

		public Task FolderClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => ClosedAsync(e, cancellationToken);

		public Task ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken)
		{
			var closed = Interlocked.Exchange(ref solution, new CancellationTokenSource());
			closed.Cancel();
			closed.Dispose();
			lock (restored)
				restored.Clear();
			return Task.CompletedTask;
		}

		void StartForSolution(string? onlyProject) => InBackground(async token => {
			var snapshot = await Extensibility.Workspaces().GetSolutionAsync(token);
			var projects = snapshot?.Projects.Select(p => p.Path)
				.Where(p => p.EndsWith(".pyproj", StringComparison.OrdinalIgnoreCase)
					&& (onlyProject == null || string.Equals(p, onlyProject, StringComparison.OrdinalIgnoreCase)))
				.ToArray() ?? [];
			foreach (string project in projects)
				await RestoreAsync(project, isFolder: false, token);
		});

		/// <summary>Restores in the background, so that opening the solution or folder does not wait for pip; closing it cancels.</summary>
		void InBackground(Func<CancellationToken, Task> work)
		{
			var token = solution.Token;
			_ = Task.Run(async () => {
				try {
					await work(token);
				} catch (OperationCanceledException) {
				} catch (Exception ex) {
					await WriteAsync("Restoring Python packages failed: " + ex.Message);
					await FlushAsync();
				}
			}, token);
		}

		/// <param name="path">A <c>.pyproj</c>, or the root of a folder workspace when <paramref name="isFolder"/>.</param>
		async Task RestoreAsync(string path, bool isFolder, CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try {
				lock (restored)
					if (restored.Contains(path))
						return;
				string folder = isFolder ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : Path.GetDirectoryName(Path.GetFullPath(path))!;
				string name = Path.GetFileName(isFolder ? folder : path);
				string? uv = ToolLocator.Locate("uv", CreatePythonEnvironmentCommand.UvOverrideVariable);
				if (PackageRestorePlan.ManifestIn(folder, uv != null) is not { } manifest)
					return;
				if (!await WantedAsync(name, manifest, cancellationToken))
					return;

				var settings = await PythonSettings.ReadAsync(Extensibility, cancellationToken);
				// A folder has no project properties: its interpreter is the one Options names or the environment in or above it.
				string? named = isFolder ? null : (await PythonProjectInterpreter.ForProjectAsync(Extensibility, path, cancellationToken)).Interpreter;
				string? python = named != null && File.Exists(named) ? named : PythonInterpreterLocator.Locate(Path.Combine(folder, manifest), settings.Interpreter);
				string? environment = python != null ? PackageRestorePlan.EnvironmentOf(python) : null;
				if (environment == null && PackageRestorePlan.NeedsEnvironment(manifest)) {
					// Never into a Python of the system's or another tool's: offer the project a .venv of its own.
					if (!await Extensibility.Shell().ShowPromptAsync(name + " has no virtual environment to install its packages into (from "
						+ manifest + "). Create .venv in its folder and install them there?", PromptOptions.OKCancel, cancellationToken))
						return;
					python = await CreatePythonEnvironmentCommand.CreateAsync(Extensibility, folder, isFolder ? null : path, cancellationToken);
					environment = python != null ? PackageRestorePlan.EnvironmentOf(python) : null;
					if (environment == null)
						return;
				}

				var step = PackageRestorePlan.StepFor(manifest, folder, python, environment, uv);
				await WriteAsync(step.Description + " of " + name + ": " + step.Executable + " " + string.Join(" ", step.Arguments));
				int exitCode;
				using (var progress = await Extensibility.Shell().StartProgressReportingAsync("Restoring Python packages", cancellationToken)) {
					progress.Report(new ProgressStatus(null, step.Description));
					(exitCode, _) = await CreatePythonEnvironmentCommand.RunAsync(step, folder, cancellationToken, line => _ = WriteAsync(line));
				}
				await FlushAsync();
				await WriteAsync(exitCode == 0
					? "Restored the packages of " + name + "."
					: "Restoring the packages of " + name + " failed (exit code " + exitCode + ").");
				if (exitCode == 0)
					lock (restored)
						restored.Add(path);
			} finally {
				gate.Release();
			}
		}

		/// <summary>Whether to restore now: the setting, or, while it is still the default, the user's answer, which then becomes the setting.</summary>
		async Task<bool> WantedAsync(string name, string manifest, CancellationToken cancellationToken)
		{
			var settings = Extensibility.Settings();
			switch (PackageRestorePlan.Decide(await settings.ReadEffectiveValueAsync(PythonSettings.RestorePackagesSetting, cancellationToken))) {
				case PackageRestoreDecision.Restore:
					return true;
				case PackageRestoreDecision.Skip:
					return false;
			}
			// One question per session, however many Python projects open; a dismissed one comes back next time.
			if (askedThisSession)
				return false;
			askedThisSession = true;
			var options = new PromptOptions<RestoreAnswer>(new ChoiceResultCollection<RestoreAnswer> {
				{ "Turn on", RestoreAnswer.On },
				{ "Keep off", RestoreAnswer.Off },
			}, 0, RestoreAnswer.Dismissed) { Title = "Python packages" };
			var answer = await Extensibility.Shell().ShowPromptAsync(name + " lists packages in " + manifest
				+ ". Install the packages of Python projects and folders into their virtual environments when they open?\n\nYou can change this later in Tools > Options > Python.",
				options, cancellationToken);
			if (answer == RestoreAnswer.Dismissed)
				return false;
			await settings.WriteValueAsync(PythonSettings.RestorePackagesSetting, answer == RestoreAnswer.On ? PythonSettings.RestoreOn : PythonSettings.RestoreOff, cancellationToken);
			return answer == RestoreAnswer.On;
		}

		enum RestoreAnswer { Dismissed, On, Off }

		/// <summary>Queues <paramref name="line"/> for the Output pad; lines keep their order though pip's two streams arrive on other threads.</summary>
		Task WriteAsync(string line)
		{
			lock (writeLock)
				return writes = writes.ContinueWith(_ => WriteCoreAsync(line), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
		}

		Task FlushAsync()
		{
			lock (writeLock)
				return writes;
		}

		async Task WriteCoreAsync(string line)
		{
			try {
				output ??= await Extensibility.Views().Output.CreateOutputChannelAsync(OutputName, CancellationToken.None);
				await output.WriteLineAsync(line);
			} catch (Exception) {
				// The Output pad is a convenience; a failed write must not stop the install.
			}
		}
	}
}
