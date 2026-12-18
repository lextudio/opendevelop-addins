// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.PythonBinding
{
	/// <summary>The interpreter a Python project names, for the files it holds.</summary>
	/// <param name="ProjectPath">The <c>.pyproj</c>'s full path.</param>
	/// <param name="Interpreter">Its InterpreterPath as a full path; null when it names none, so the usual search applies.</param>
	public sealed record PythonProjectInterpreter(string ProjectPath, string? Interpreter)
	{
		public const string PropertyName = "InterpreterPath";

		/// <summary>The Python project that holds <paramref name="file"/> (or whose folder does), with its interpreter; null when none does.</summary>
		public static async Task<PythonProjectInterpreter?> ForFileAsync(OpenDevelopExtensibility extensibility, string file, CancellationToken cancellationToken)
		{
			try {
				var solution = await extensibility.Workspaces().GetSolutionAsync(cancellationToken);
				var projects = solution?.Projects.Where(p => p.Path.EndsWith(".pyproj", StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
				var project = projects.FirstOrDefault(p => p.Files.Any(f => SamePath(f.FilePath, file)))
					?? projects.Where(p => IsUnder(file, Path.GetDirectoryName(p.Path)!)).OrderByDescending(p => p.Path.Length).FirstOrDefault();
				return project == null ? null : await ForProjectAsync(extensibility, project.Path, cancellationToken);
			} catch (ArgumentException) {
				return null;
			}
		}

		public static async Task<PythonProjectInterpreter> ForProjectAsync(OpenDevelopExtensibility extensibility, string projectPath, CancellationToken cancellationToken)
		{
			var properties = await extensibility.Workspaces().GetProjectPropertiesAsync(projectPath, [PropertyName], cancellationToken);
			return new PythonProjectInterpreter(projectPath, Resolve(projectPath, properties.TryGetValue(PropertyName, out string? value) ? value : null));
		}

		/// <summary>InterpreterPath as a full path, relative to the project's folder.</summary>
		public static string? Resolve(string projectPath, string? value)
			=> string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, value.Trim()));

		/// <summary>
		/// What to write as InterpreterPath for <paramref name="python"/>: nothing (null) when it is the environment the project would find on
		/// its own (the first of <see cref="PythonEnvironments.LocalNames"/> in its folder), so the project works on every OS; a path relative
		/// to the project when it lies in the project's folder; the full path otherwise.
		/// </summary>
		public static string? ValueFor(string projectPath, string python, bool isWindows)
		{
			string folder = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
			string full = Path.GetFullPath(python);
			string? automatic = PythonEnvironments.LocalNames.Select(name => PythonEnvironments.InterpreterIn(Path.Combine(folder, name), isWindows)).FirstOrDefault(p => p != null);
			if (automatic != null && SamePath(automatic, full))
				return null;
			return IsUnder(full, folder) ? Path.GetRelativePath(folder, full) : full;
		}

		static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
			OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

		static bool IsUnder(string path, string folder)
			=> Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder).TrimEnd('/', '\\') + Path.DirectorySeparatorChar,
				OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>The Select Python Interpreter dialog: the interpreters found, and the path of the chosen one, which can be typed or browsed to.</summary>
	public sealed class InterpreterPickerForm : NotifyPropertyChangedObject
	{
		readonly IReadOnlyList<PythonEnvironment> environments;
		int selectedIndex = -1;
		string path = "";

		internal InterpreterPickerForm(OpenDevelopExtensibility extensibility, string message, IReadOnlyList<PythonEnvironment> environments, string? current)
		{
			this.environments = environments;
			Message = message;
			foreach (var environment in environments)
				Items.Add(environment.DisplayName + "\n" + environment.Python);
			path = current ?? "";
			selectedIndex = current == null ? -1 : environments.ToList().FindIndex(e => string.Equals(e.Python, current, StringComparison.OrdinalIgnoreCase));
			Browse = new AsyncCommand(async (_, ct) => {
				string? chosen = await extensibility.Shell().ShowOpenFileDialogAsync(new FileDialogOptions { Title = "Python interpreter" }, ct);
				if (chosen != null)
					Path = chosen;
			}) { CanExecute = true };
		}

		public string Message { get; }
		public ObservableList<string> Items { get; } = new();
		public AsyncCommand Browse { get; }

		public int SelectedIndex {
			get => selectedIndex;
			set {
				if (SetProperty(ref selectedIndex, value) && value >= 0 && value < environments.Count)
					Path = environments[value].Python;
			}
		}

		public string Path { get => path; set => SetProperty(ref path, value ?? ""); }

		internal static readonly string Xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="12" MinWidth="560">
				<Grid.ColumnDefinitions>
					<ColumnDefinition Width="Auto" />
					<ColumnDefinition Width="*" />
					<ColumnDefinition Width="Auto" />
				</Grid.ColumnDefinitions>
				<Grid.RowDefinitions>
					<RowDefinition Height="Auto" /><RowDefinition Height="*" /><RowDefinition Height="Auto" />
				</Grid.RowDefinitions>
				<TextBlock x:Name="MessageText" Grid.ColumnSpan="3" Text="{Binding Message}" TextWrapping="Wrap" Margin="0,0,0,8" />
				<ListBox x:Name="EnvironmentList" Grid.Row="1" Grid.ColumnSpan="3" Height="240" ItemsSource="{Binding Items}" SelectedIndex="{Binding SelectedIndex}" />
				<TextBlock Grid.Row="2" Text="Interpreter:" VerticalAlignment="Center" Margin="0,8,6,0" />
				<TextBox x:Name="PathBox" Grid.Row="2" Grid.Column="1" Margin="0,8,0,0" Text="{Binding Path, UpdateSourceTrigger=PropertyChanged}" />
				<Button x:Name="BrowseButton" Grid.Row="2" Grid.Column="2" Content="Browse..." Command="{Binding Browse}" Margin="6,8,0,0" Padding="10,1" />
			</Grid>
			""";
	}

	/// <summary>
	/// Project > Select Python Interpreter: lists every interpreter found for the project (its virtual environments first, then the
	/// active one, conda, pyenv, uv, installed and system Pythons) and writes the choice to the project's InterpreterPath, which Run,
	/// Debug and F5 then use.
	/// </summary>
	[Contribution]
	public sealed class SelectPythonInterpreterCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Select Python Interpreter...") {
			Placements = [CommandPlacement.KnownPlacements.ProjectMenu, CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = PythonProjectCommands.ForPythonProject,
			EnabledWhen = PythonProjectCommands.ForPythonProject,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await PythonProjectCommands.ActiveProjectAsync(Extensibility, context, cancellationToken) is not { } projectPath)
				return;
			await ChooseAsync(Extensibility, projectPath, cancellationToken);
		}

		/// <summary>Lets the user choose the interpreter of the Python project <paramref name="projectPath"/>.</summary>
		internal static async Task ChooseAsync(OpenDevelopExtensibility Extensibility, string projectPath, CancellationToken cancellationToken)
		{
			var current = await PythonProjectInterpreter.ForProjectAsync(Extensibility, projectPath, cancellationToken);
			var environments = PythonEnvironments.Discover(Path.GetDirectoryName(projectPath));
			string? effective = current.Interpreter ?? environments.FirstOrDefault()?.Python;
			string message = environments.Count == 0
				? "No Python interpreter was found. Create a virtual environment (Project > Create Python Environment), or browse to one."
				: "Choose the interpreter " + Path.GetFileName(projectPath) + " runs, debugs and checks code with."
					+ (current.Interpreter == null ? " It now uses the one found automatically." : "");
			var form = new InterpreterPickerForm(Extensibility, message, environments, effective);
			if (await Extensibility.Shell().ShowDialogAsync(new RemoteUserControl(form, InterpreterPickerForm.Xaml), "Select Python Interpreter", DialogOption.OKCancel, cancellationToken) != DialogResult.OK)
				return;
			string chosen = form.Path.Trim();
			if (chosen.Length == 0)
				return;
			if (!File.Exists(chosen)) {
				await Extensibility.Shell().ShowPromptAsync("The interpreter does not exist: " + chosen, PromptOptions.OK, cancellationToken);
				return;
			}
			await PythonProjectCommands.SetInterpreterAsync(Extensibility, projectPath, chosen, cancellationToken);
		}
	}

	/// <summary>
	/// A click on the status bar's interpreter entry: chooses the interpreter of the Python project the entry names (that of the
	/// Python file in front, else the startup one, else the first).
	/// </summary>
	[Contribution]
	public sealed class PythonInterpreterStatusCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Choose Python Interpreter");

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if ((PythonTyEnvironment.StatusProject ?? PythonTyEnvironment.ChooseProject(await Extensibility.Workspaces().GetSolutionAsync(cancellationToken))) is { } projectPath)
				await SelectPythonInterpreterCommand.ChooseAsync(Extensibility, projectPath, cancellationToken);
		}
	}

	/// <summary>
	/// Project > Create Python Environment: makes a <c>.venv</c> in the project's folder (with uv when it is installed, else with the
	/// interpreter's own venv module), installs <c>requirements.txt</c> into it, and has the project use it.
	/// </summary>
	[Contribution]
	public sealed class CreatePythonEnvironmentCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Create Python Environment") {
			Placements = [CommandPlacement.KnownPlacements.ProjectMenu, CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = PythonProjectCommands.ForPythonProject,
			EnabledWhen = PythonProjectCommands.ForPythonProject,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await PythonProjectCommands.ActiveProjectAsync(Extensibility, context, cancellationToken) is not { } projectPath)
				return;
			await CreateAsync(Extensibility, Path.GetDirectoryName(projectPath)!, projectPath, cancellationToken);
		}

		/// <summary>
		/// Creates the <c>.venv</c> of <paramref name="folder"/> (or offers the one that exists) and has the project use it; returns its
		/// interpreter, or null when none was made (the user has been told why). For a folder workspace (<paramref name="projectPath"/>
		/// null) there is no project to write InterpreterPath to: the folder's <c>.venv</c> is the interpreter its files find anyway.
		/// </summary>
		internal static async Task<string?> CreateAsync(OpenDevelopExtensibility Extensibility, string folder, string? projectPath, CancellationToken cancellationToken)
		{
			bool isWindows = OperatingSystem.IsWindows();
			string target = Path.Combine(folder, PythonEnvironments.LocalNames[0]);
			if (PythonEnvironments.InterpreterIn(target, isWindows) is { } existing) {
				if (projectPath == null)
					return existing;
				if (!await Extensibility.Shell().ShowPromptAsync(Path.GetFileName(target) + " already exists in the project's folder. Use it?", PromptOptions.OKCancel, cancellationToken))
					return null;
				await PythonProjectCommands.SetInterpreterAsync(Extensibility, projectPath, existing, cancellationToken);
				return existing;
			}
			// The base: the interpreter the project uses now when that is no virtual environment, else the first that is not.
			string? currentInterpreter = projectPath != null ? (await PythonProjectInterpreter.ForProjectAsync(Extensibility, projectPath, cancellationToken)).Interpreter : null;
			var environments = PythonEnvironments.Discover(folder);
			string? basePython = (currentInterpreter != null && environments.FirstOrDefault(e => e.Python == currentInterpreter) is { IsVirtual: false } chosen ? chosen.Python : null)
				?? environments.FirstOrDefault(e => !e.IsVirtual)?.Python;
			string? uv = ToolLocator.Locate("uv", UvOverrideVariable);
			if (basePython == null && uv == null) {
				await Extensibility.Shell().ShowPromptAsync("No Python was found to create the environment with. Install Python or uv (https://docs.astral.sh/uv/).", PromptOptions.OK, cancellationToken);
				return null;
			}
			var steps = EnvironmentPlan.For(folder, target, basePython, uv, isWindows);
			using (var progress = await Extensibility.Shell().StartProgressReportingAsync("Creating the Python environment", cancellationToken)) {
				foreach (var step in steps) {
					progress.Report(new ProgressStatus(null, step.Description));
					var (exitCode, output) = await RunAsync(step, folder, cancellationToken);
					if (exitCode != 0) {
						await Extensibility.Shell().ShowPromptAsync(step.Description + " failed (exit code " + exitCode + "):\n\n" + Tail(output), PromptOptions.ErrorConfirm, cancellationToken);
						return null;
					}
				}
			}
			if (PythonEnvironments.InterpreterIn(target, isWindows) is not { } python)
				return null;
			if (projectPath != null)
				await PythonProjectCommands.SetInterpreterAsync(Extensibility, projectPath, python, cancellationToken);
			return python;
		}

		/// <summary>Names the uv to use instead of searching for it.</summary>
		public const string UvOverrideVariable = "OD_UV_BIN";

		/// <summary>Runs <paramref name="step"/> in <paramref name="folder"/>; <paramref name="line"/> gets each line of its output as it comes.</summary>
		internal static async Task<(int ExitCode, string Output)> RunAsync(EnvironmentStep step, string folder, CancellationToken cancellationToken, Action<string>? line = null)
		{
			var info = new ProcessStartInfo(step.Executable) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
			foreach (string argument in step.Arguments)
				info.ArgumentList.Add(argument);
			// A virtual environment the IDE was started in must not receive the packages.
			info.Environment.Remove("VIRTUAL_ENV");
			foreach (var (name, value) in step.Environment)
				info.Environment[name] = value;
			var output = new StringBuilder();
			using var process = new Process { StartInfo = info };
			void Received(string? data)
			{
				if (data == null)
					return;
				lock (output)
					output.AppendLine(data);
				line?.Invoke(data);
			}
			process.OutputDataReceived += (_, e) => Received(e.Data);
			process.ErrorDataReceived += (_, e) => Received(e.Data);
			try {
				process.Start();
			} catch (System.ComponentModel.Win32Exception ex) {
				return (-1, ex.Message);
			}
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			try {
				await process.WaitForExitAsync(cancellationToken);
			} catch (OperationCanceledException) {
				try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
				throw;
			}
			lock (output)
				return (process.ExitCode, output.ToString());
		}

		internal static string Tail(string output)
		{
			var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 15)));
		}
	}

	/// <summary>One program Create Python Environment runs.</summary>
	public sealed record EnvironmentStep(string Description, string Executable, IReadOnlyList<string> Arguments)
	{
		/// <summary>Variables set for the program besides the IDE's own.</summary>
		public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
	}

	/// <summary>The programs that create a virtual environment and install a project's requirements into it.</summary>
	public static class EnvironmentPlan
	{
		/// <summary>
		/// With uv: <c>uv venv [--python base] target</c>, then <c>uv pip install --python env -r requirements.txt</c>. Without it:
		/// <c>base -m venv target</c>, then <c>env -m pip install -r requirements.txt</c>. The requirements step only when the file exists.
		/// </summary>
		public static IReadOnlyList<EnvironmentStep> For(string folder, string target, string? basePython, string? uv, bool isWindows)
		{
			if (basePython == null && uv == null)
				throw new ArgumentException("Creating an environment needs a Python or uv.");
			var steps = new List<EnvironmentStep>();
			string name = Path.GetFileName(target);
			string python = isWindows ? Path.Combine(target, "Scripts", "python.exe") : Path.Combine(target, "bin", "python");
			string requirements = Path.Combine(folder, "requirements.txt");
			if (uv != null) {
				var arguments = new List<string> { "venv" };
				if (basePython != null)
					arguments.AddRange(["--python", basePython]);
				arguments.Add(target);
				steps.Add(new EnvironmentStep("Creating " + name, uv, arguments));
				if (File.Exists(requirements))
					steps.Add(new EnvironmentStep("Installing requirements.txt", uv, ["pip", "install", "--python", python, "-r", requirements]));
			} else {
				steps.Add(new EnvironmentStep("Creating " + name, basePython!, ["-m", "venv", target]));
				if (File.Exists(requirements))
					steps.Add(new EnvironmentStep("Installing requirements.txt", python, ["-m", "pip", "install", "-r", requirements]));
			}
			return steps;
		}
	}

	static class PythonProjectCommands
	{
		/// <summary>Shown on Python projects only.</summary>
		internal static ActivationConstraint ForPythonProject => ActivationConstraint.ClientContext(ClientContextKey.Project.Language, "^Python$");

		internal static async Task<string?> ActiveProjectAsync(OpenDevelopExtensibility extensibility, IClientContext context, CancellationToken cancellationToken)
		{
			var project = await extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
			if (project != null && project.Path.EndsWith(".pyproj", StringComparison.OrdinalIgnoreCase))
				return project.Path;
			await extensibility.Shell().ShowPromptAsync("Select a Python project (.pyproj) first.", PromptOptions.OK, cancellationToken);
			return null;
		}

		/// <summary>Writes InterpreterPath for <paramref name="python"/> (see <see cref="PythonProjectInterpreter.ValueFor"/>).</summary>
		internal static Task SetInterpreterAsync(OpenDevelopExtensibility extensibility, string projectPath, string python, CancellationToken cancellationToken)
		{
			string? value = PythonProjectInterpreter.ValueFor(projectPath, python, OperatingSystem.IsWindows());
			return extensibility.Workspaces().UpdateAsync(batch => batch.SetProperty(projectPath, PythonProjectInterpreter.PropertyName, value), cancellationToken);
		}
	}
}
